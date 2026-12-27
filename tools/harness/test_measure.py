"""Tests of measure.py: an adapter that does not start, dies, hangs or writes no image never gives "ok".

Usage: python -I tools/harness/test_measure.py
The test adapters are small Python programs launched with this same interpreter.
"""
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import measure  # noqa: E402

TARGET = (120, 64, 215)


def ppm(path, colour, side=8):
    with open(path, "wb") as f:
        f.write(b"P6\n%d %d\n255\n" % (side, side) + bytes(colour) * (side * side))


def adapter(code):
    """A fake adapter. It takes PDF SIDE PREFIX PAGE like the real one."""
    return [sys.executable, "-I", "-c", code]


def writes(colour):
    return adapter("import sys; open(sys.argv[3] + '_p1.ppm', 'wb').write(b'P6\\n4 4\\n255\\n' + bytes(%r) * 16)"
                   % (tuple(colour),))


class MeasureConformance(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.prefix = os.path.join(self.tmp.name, "conf_test")
        # An old image with the right colour: if anything read it, the verdict would be "ok".
        ppm(self.prefix + "_p1.ppm", TARGET)

    def tearDown(self):
        self.tmp.cleanup()

    def measure(self, cmd, limit=20):
        return measure.measure_conformance(cmd, "does_not_matter.pdf", 100, self.prefix, TARGET, limit)

    def test_an_adapter_that_does_not_exist_is_an_error(self):
        r = self.measure([os.path.join(self.tmp.name, "does_not_exist.exe")])
        self.assertEqual("wont_start", r["verdict"])
        self.assertFalse(os.path.exists(self.prefix + "_p1.ppm"))

    def test_an_adapter_that_ends_without_an_image_does_not_use_the_old_one(self):
        self.assertEqual("no_output", self.measure(adapter("pass"))["verdict"])

    def test_an_adapter_that_dies_on_start_is_a_crash(self):
        # 0xE0434352 is the exit code of an uncaught .NET exception, such as the one for a missing assembly.
        self.assertEqual("crash", self.measure(adapter("import os; os._exit(-532462766)"))["verdict"])

    def test_an_adapter_that_hangs_is_a_hang(self):
        self.assertEqual("hang", self.measure(adapter("import time; time.sleep(30)"), limit=1)["verdict"])

    def test_a_new_image_is_compared_with_the_target(self):
        self.assertEqual("ok", self.measure(writes(TARGET))["verdict"])
        self.assertEqual("wrong", self.measure(writes((255, 255, 255)))["verdict"])


if __name__ == "__main__":
    unittest.main()
