using System.Globalization;

namespace MotorPdf.Graphics.Functions;

/// <summary>
/// Type 4: a small PostScript program (ISO 32000-2, 7.10.5). The text is compiled once into a flat list of
/// instructions, with "if" and "ifelse" turned into jumps. Evaluation runs on a stack of at most 100 values and
/// stops after <c>MaxType4Operations</c> steps. Any error (type mismatch, stack under or overflow, division by zero,
/// too many steps) gives zeros, as the contract asks.
/// </summary>
internal sealed class PostScriptFunction : IPdfFunction
{
    private const int MaxStack = 100;
    private const int MaxProgram = 100_000;

    private readonly Instruction[] _program;
    private readonly double[] _domain, _range;
    private readonly int _maxSteps;

    private PostScriptFunction(Instruction[] program, double[] domain, double[] range, int maxSteps)
    {
        (_program, _domain, _range, _maxSteps) = (program, domain, range, maxSteps);
    }

    public static PostScriptFunction Create(byte[] text, double[] domain, double[] range, int maxSteps)
    {
        var program = new Compiler(text).Compile();
        return new PostScriptFunction(program, domain, range, Math.Max(1, maxSteps));
    }

    public int Inputs => _domain.Length / 2;
    public int Outputs => _range.Length / 2;

    public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
    {
        int n = Math.Min(Outputs, output.Length);
        Span<Value> stack = stackalloc Value[MaxStack];
        int top = 0;
        for (int i = 0; i < Inputs; i++)
            stack[top++] = Value.Real(FunctionReader.Clip(i < input.Length ? input[i] : 0, _domain[2 * i], _domain[2 * i + 1]));

        if (!Run(stack, ref top) || top < n)
        {
            output[..n].Clear();
            return;
        }

        // The outputs are the values left on the stack, bottom to top. Extra values below them are ignored.
        for (int j = 0; j < n; j++)
        {
            var v = stack[top - n + j];
            double d = v.Kind == Kind.Bool ? (v.Number != 0 ? 1 : 0) : v.Number;
            output[j] = FunctionReader.Clip(d, _range[2 * j], _range[2 * j + 1]);
        }
    }

    private bool Run(Span<Value> s, ref int top)
    {
        int steps = 0;
        for (int pc = 0; pc < _program.Length; pc++)
        {
            if (++steps > _maxSteps) return false;
            var ins = _program[pc];
            switch (ins.Op)
            {
                case Op.Push:
                    if (top == MaxStack) return false;
                    s[top++] = ins.Operand;
                    break;
                case Op.JumpIfFalse:
                    if (top < 1 || s[top - 1].Kind != Kind.Bool) return false;
                    if (s[--top].Number == 0) pc = ins.Target - 1;
                    break;
                case Op.Jump:
                    pc = ins.Target - 1;
                    break;
                default:
                    if (!Execute(ins.Op, s, ref top)) return false;
                    break;
            }
        }

        return true;
    }

    private static bool Execute(Op op, Span<Value> s, ref int top)
    {
        switch (op)
        {
            // Stack
            case Op.Pop:
                if (top < 1) return false;
                top--;
                return true;
            case Op.Dup:
                if (top < 1 || top == MaxStack) return false;
                s[top] = s[top - 1];
                top++;
                return true;
            case Op.Exch:
                if (top < 2) return false;
                (s[top - 1], s[top - 2]) = (s[top - 2], s[top - 1]);
                return true;
            case Op.Copy:
            {
                if (top < 1 || s[top - 1].Kind != Kind.Int) return false;
                double count = s[--top].Number;
                if (count < 0 || count > top || top + count > MaxStack) return false;
                int c = (int)count;
                for (int i = 0; i < c; i++) s[top + i] = s[top - c + i];
                top += c;
                return true;
            }
            case Op.Index:
            {
                if (top < 1 || s[top - 1].Kind != Kind.Int) return false;
                double k = s[--top].Number;
                if (k < 0 || k >= top) return false;
                s[top] = s[top - 1 - (int)k];
                top++;
                return true;
            }
            case Op.Roll:
            {
                if (top < 2 || s[top - 1].Kind != Kind.Int || s[top - 2].Kind != Kind.Int) return false;
                double j = s[--top].Number, count = s[--top].Number;
                if (count < 0 || count > top) return false;
                int c = (int)count;
                if (c == 0) return true;
                int shift = (int)(((long)j % c + c) % c);
                if (shift == 0) return true;
                // Rotate the top c values up by shift: reverse all, then reverse each part.
                var part = s.Slice(top - c, c);
                part.Reverse();
                part[..shift].Reverse();
                part[shift..].Reverse();
                return true;
            }

            // One number in, one out
            case Op.Abs or Op.Neg or Op.Ceiling or Op.Floor or Op.Round or Op.Truncate or Op.Cvi or Op.Cvr
                or Op.Sqrt or Op.Sin or Op.Cos or Op.Ln or Op.Log:
            {
                if (top < 1 || s[top - 1].Kind == Kind.Bool) return false;
                var a = s[top - 1];
                double x = a.Number;
                Value r;
                switch (op)
                {
                    case Op.Abs: r = a.Kind == Kind.Int ? Value.Int(Math.Abs(x)) : Value.Real(Math.Abs(x)); break;
                    case Op.Neg: r = a.Kind == Kind.Int ? Value.Int(-x) : Value.Real(-x); break;
                    // Rounding keeps the type: an integer stays an integer, a real stays a real.
                    case Op.Ceiling: r = a with { Number = Math.Ceiling(x) }; break;
                    case Op.Floor: r = a with { Number = Math.Floor(x) }; break;
                    case Op.Round: r = a with { Number = Math.Floor(x + 0.5) }; break; // PostScript rounds halves up
                    case Op.Truncate: r = a with { Number = Math.Truncate(x) }; break;
                    case Op.Cvi:
                        if (Math.Abs(x) > int.MaxValue) return false;
                        r = Value.Int(Math.Truncate(x));
                        break;
                    case Op.Cvr: r = Value.Real(x); break;
                    case Op.Sqrt:
                        if (x < 0) return false;
                        r = Value.Real(Math.Sqrt(x));
                        break;
                    case Op.Sin: r = Value.Real(Math.Sin(x * Math.PI / 180)); break;
                    case Op.Cos: r = Value.Real(Math.Cos(x * Math.PI / 180)); break;
                    case Op.Ln:
                        if (x <= 0) return false;
                        r = Value.Real(Math.Log(x));
                        break;
                    default: // Log
                        if (x <= 0) return false;
                        r = Value.Real(Math.Log10(x));
                        break;
                }

                s[top - 1] = r;
                return true;
            }

            // Two numbers in, one out
            case Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Idiv or Op.Mod or Op.Exp or Op.Atan or Op.Bitshift:
            {
                if (top < 2 || s[top - 1].Kind == Kind.Bool || s[top - 2].Kind == Kind.Bool) return false;
                var b = s[--top];
                var a = s[top - 1];
                bool ints = a.Kind == Kind.Int && b.Kind == Kind.Int;
                double x = a.Number, y = b.Number;
                Value r;
                switch (op)
                {
                    case Op.Add: r = Arith(x + y, ints); break;
                    case Op.Sub: r = Arith(x - y, ints); break;
                    case Op.Mul: r = Arith(x * y, ints); break;
                    case Op.Div:
                        if (y == 0) return false;
                        r = Value.Real(x / y);
                        break;
                    case Op.Idiv or Op.Mod:
                        if (!ints || y == 0) return false;
                        // Both truncate toward zero, so the remainder has the sign of the dividend, as in PostScript.
                        r = Value.Int(op == Op.Idiv ? Math.Truncate(x / y) : x % y);
                        break;
                    case Op.Exp:
                    {
                        double p = Math.Pow(x, y);
                        if (!double.IsFinite(p)) return false;
                        r = Value.Real(p);
                        break;
                    }
                    case Op.Atan:
                    {
                        if (x == 0 && y == 0) return false;
                        double deg = Math.Atan2(x, y) * 180 / Math.PI;
                        r = Value.Real(deg < 0 ? deg + 360 : deg);
                        break;
                    }
                    default: // Bitshift
                    {
                        if (!ints) return false;
                        int v = (int)x, shift = (int)y;
                        r = Value.Int(shift >= 32 || shift <= -32 ? 0 : shift >= 0 ? v << shift : (int)((uint)v >> -shift));
                        break;
                    }
                }

                s[top - 1] = r;
                return true;
            }

            // Comparisons: numbers with numbers, booleans with booleans (eq and ne only)
            case Op.Eq or Op.Ne or Op.Gt or Op.Ge or Op.Lt or Op.Le:
            {
                if (top < 2) return false;
                var b = s[--top];
                var a = s[top - 1];
                bool aBool = a.Kind == Kind.Bool, bBool = b.Kind == Kind.Bool;
                if (aBool != bBool) return false;
                if (aBool && op is not (Op.Eq or Op.Ne)) return false;
                bool result = op switch
                {
                    Op.Eq => a.Number == b.Number,
                    Op.Ne => a.Number != b.Number,
                    Op.Gt => a.Number > b.Number,
                    Op.Ge => a.Number >= b.Number,
                    Op.Lt => a.Number < b.Number,
                    _ => a.Number <= b.Number,
                };
                s[top - 1] = Value.Bool(result);
                return true;
            }

            // Logic: bitwise on integers, logical on booleans
            case Op.And or Op.Or or Op.Xor:
            {
                if (top < 2) return false;
                var b = s[--top];
                var a = s[top - 1];
                if (a.Kind != b.Kind || a.Kind == Kind.Real) return false;
                if (a.Kind == Kind.Bool)
                {
                    bool p = a.Number != 0, q = b.Number != 0;
                    s[top - 1] = Value.Bool(op == Op.And ? p && q : op == Op.Or ? p || q : p ^ q);
                }
                else
                {
                    int p = (int)a.Number, q = (int)b.Number;
                    s[top - 1] = Value.Int(op == Op.And ? p & q : op == Op.Or ? p | q : p ^ q);
                }

                return true;
            }
            case Op.Not:
            {
                if (top < 1) return false;
                var a = s[top - 1];
                if (a.Kind == Kind.Real) return false;
                s[top - 1] = a.Kind == Kind.Bool ? Value.Bool(a.Number == 0) : Value.Int(~(int)a.Number);
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>Integer arithmetic stays integer while it fits in 32 bits, as in PostScript, and becomes real otherwise.</summary>
    private static Value Arith(double v, bool ints) => ints && v >= int.MinValue && v <= int.MaxValue ? Value.Int(v) : Value.Real(v);

    private enum Kind : byte { Real, Int, Bool }

    private readonly record struct Value(double Number, Kind Kind)
    {
        public static Value Real(double v) => new(v, Kind.Real);
        public static Value Int(double v) => new(v, Kind.Int);
        public static Value Bool(bool v) => new(v ? 1 : 0, Kind.Bool);
    }

    private enum Op : byte
    {
        Push, Jump, JumpIfFalse,
        Abs, Add, Atan, Ceiling, Cos, Cvi, Cvr, Div, Exp, Floor, Idiv, Ln, Log, Mod, Mul, Neg, Round, Sin, Sqrt, Sub, Truncate,
        And, Bitshift, Eq, Ge, Gt, Le, Lt, Ne, Not, Or, Xor,
        Copy, Dup, Exch, Index, Pop, Roll,
    }

    private readonly record struct Instruction(Op Op, Value Operand = default, int Target = 0);

    private static readonly Dictionary<string, Op> Operators = new(StringComparer.Ordinal)
    {
        ["abs"] = Op.Abs, ["add"] = Op.Add, ["atan"] = Op.Atan, ["ceiling"] = Op.Ceiling, ["cos"] = Op.Cos,
        ["cvi"] = Op.Cvi, ["cvr"] = Op.Cvr, ["div"] = Op.Div, ["exp"] = Op.Exp, ["floor"] = Op.Floor,
        ["idiv"] = Op.Idiv, ["ln"] = Op.Ln, ["log"] = Op.Log, ["mod"] = Op.Mod, ["mul"] = Op.Mul, ["neg"] = Op.Neg,
        ["round"] = Op.Round, ["sin"] = Op.Sin, ["sqrt"] = Op.Sqrt, ["sub"] = Op.Sub, ["truncate"] = Op.Truncate,
        ["and"] = Op.And, ["bitshift"] = Op.Bitshift, ["eq"] = Op.Eq, ["ge"] = Op.Ge, ["gt"] = Op.Gt, ["le"] = Op.Le,
        ["lt"] = Op.Lt, ["ne"] = Op.Ne, ["not"] = Op.Not, ["or"] = Op.Or, ["xor"] = Op.Xor,
        ["copy"] = Op.Copy, ["dup"] = Op.Dup, ["exch"] = Op.Exch, ["index"] = Op.Index, ["pop"] = Op.Pop, ["roll"] = Op.Roll,
    };

    /// <summary>Turns "{ ... { ... } if ... }" into instructions. Throws PdfFormatException on text it cannot read.</summary>
    private sealed class Compiler(byte[] text)
    {
        private const int MaxNesting = 100;
        private int _pos, _depth;
        private readonly List<Instruction> _out = [];

        public Instruction[] Compile()
        {
            if (NextToken() != "{") throw Bad("the program must start with {");
            CompileBlockBody();
            return [.. _out];
        }

        /// <summary>Compiles tokens up to the closing brace of the current block.</summary>
        private void CompileBlockBody()
        {
            while (true)
            {
                string? token = NextToken() ?? throw Bad("missing }");
                if (token == "}") return;
                if (token == "{")
                {
                    CompileConditional();
                    continue;
                }

                Emit(token);
            }
        }

        /// <summary>After "{": "{a} if" or "{a} {b} ifelse".</summary>
        private void CompileConditional()
        {
            if (++_depth > MaxNesting) throw Bad("procedures nested too deeply");
            int jumpIfFalse = Add(new Instruction(Op.JumpIfFalse));
            CompileBlockBody();
            string? next = NextToken();
            if (next == "if")
            {
                Patch(jumpIfFalse, _out.Count);
                _depth--;
                return;
            }

            if (next != "{") throw Bad("a procedure must be followed by if, or by a second procedure and ifelse");
            int jumpOverElse = Add(new Instruction(Op.Jump));
            Patch(jumpIfFalse, _out.Count);
            CompileBlockBody();
            if (NextToken() != "ifelse") throw Bad("two procedures must be followed by ifelse");
            Patch(jumpOverElse, _out.Count);
            _depth--;
        }

        private void Emit(string token)
        {
            if (token == "true" || token == "false")
                Add(new Instruction(Op.Push, Value.Bool(token == "true")));
            else if (Operators.TryGetValue(token, out var op))
                Add(new Instruction(op));
            else if (IsInteger(token) && long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long i) && i is >= int.MinValue and <= int.MaxValue)
                Add(new Instruction(Op.Push, Value.Int(i)));
            else if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d))
                Add(new Instruction(Op.Push, Value.Real(d)));
            else
                throw Bad($"unknown operator '{(token.Length > 20 ? token[..20] : token)}'");
        }

        private static bool IsInteger(string t)
        {
            int start = t.Length > 0 && (t[0] == '+' || t[0] == '-') ? 1 : 0;
            if (start == t.Length) return false;
            for (int i = start; i < t.Length; i++)
                if (t[i] < '0' || t[i] > '9') return false;
            return true;
        }

        private int Add(Instruction i)
        {
            if (_out.Count >= MaxProgram) throw new PdfLimitException("Function type 4 program is too long.");
            _out.Add(i);
            return _out.Count - 1;
        }

        private void Patch(int at, int target) => _out[at] = _out[at] with { Target = target };

        private string? NextToken()
        {
            while (_pos < text.Length)
            {
                byte c = text[_pos];
                if (c == '%')
                {
                    while (_pos < text.Length && text[_pos] != '\n' && text[_pos] != '\r') _pos++;
                }
                else if (c is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or 0)
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (_pos >= text.Length) return null;
            if (text[_pos] is (byte)'{' or (byte)'}') return ((char)text[_pos++]).ToString();
            int start = _pos;
            while (_pos < text.Length && text[_pos] is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or 0 or (byte)'{' or (byte)'}' or (byte)'%'))
                _pos++;
            if (_pos - start > 64) throw Bad("token too long");
            return System.Text.Encoding.ASCII.GetString(text, start, _pos - start);
        }

        private static PdfFormatException Bad(string what) => new($"Function type 4: {what}.");
    }
}
