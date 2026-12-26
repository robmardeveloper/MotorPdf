using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Tests;

/// <summary>The MQ arithmetic decoder shared by JPEG 2000 and JBIG2.</summary>
public class MqDecoderTests
{
    // The test sequence of ITU T.88, annex H.2: 256 decisions, all in one context, and the 30 bytes the coder gives.
    private static readonly byte[] Decisions = Convert.FromHexString(
        "00020051000000C0035287 2AAAAAAAAA82C02000FCD79EF6BF7FED904F46A3BF".Replace(" ", ""));

    private static readonly byte[] Coded = Convert.FromHexString(
        "84C73BFCE1A143040220000041 0DBB86F4317FFF88FF37471ADB6ADFFFAC".Replace(" ", ""));

    private static byte[] DecodeAll(MqDecoder mq, Func<int> decode)
    {
        var bytes = new byte[Decisions.Length];
        for (int i = 0; i < bytes.Length * 8; i++)
            bytes[i >> 3] |= (byte)(decode() << (7 - (i & 7)));
        return bytes;
    }

    [Fact]
    public void Decodes_the_test_sequence_of_the_standard()
    {
        var mq = new MqDecoder(1);
        mq.Start(Coded, 0, Coded.Length);
        Assert.Equal(Decisions, DecodeAll(mq, () => mq.Decode(0)));
    }

    [Fact]
    public void Decodes_the_same_with_a_separate_set_of_contexts()
    {
        var mq = new MqDecoder();
        var contexts = new MqContexts(3);
        var data = new byte[Coded.Length + 5];
        Coded.CopyTo(data, 5);
        mq.Start(data, 5, Coded.Length);
        Assert.Equal(Decisions, DecodeAll(mq, () => mq.Decode(contexts, 2)));
    }

    [Fact]
    public void A_copy_of_the_contexts_does_not_follow_the_original()
    {
        var mq = new MqDecoder();
        var contexts = new MqContexts(1);
        mq.Start(Coded, 0, Coded.Length);
        for (int i = 0; i < 40; i++) mq.Decode(contexts, 0);
        var copy = contexts.Clone();
        byte state = contexts.State[0], mps = contexts.Mps[0];
        for (int i = 0; i < 40; i++) mq.Decode(contexts, 0);
        Assert.Equal((state, mps), (copy.State[0], copy.Mps[0]));
        Assert.NotEqual((contexts.State[0], contexts.Mps[0]), (copy.State[0], copy.Mps[0]));

        contexts.Reset();
        Assert.Equal((0, 0), (contexts.State[0], contexts.Mps[0]));
    }

    [Fact]
    public void Past_the_end_it_reads_ones_and_stays_at_the_marker()
    {
        var mq = new MqDecoder(1);
        mq.Start(Coded, 0, Coded.Length);
        for (int i = 0; i < 2000; i++) mq.Decode(0);
        // The coded data ends with the FF AC marker: the decoder stops in front of it.
        Assert.Equal(Coded.Length - 2, mq.Position);
    }
}
