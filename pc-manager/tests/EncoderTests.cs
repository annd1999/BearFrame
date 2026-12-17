using System;
using System.Drawing;

internal static class EncoderTests
{
    private static void Equal(int actual, int expected, string name)
    {
        if (actual != expected) throw new Exception(name + ": expected " + expected + ", got " + actual);
    }

    public static int Main()
    {
        using (var white = new Bitmap(1200, 1600))
        {
            using (Graphics g = Graphics.FromImage(white)) g.Clear(Color.White);
            using (FrameData frame = FrameEncoder.Encode(white))
            {
                Equal(frame.Payload.Length, 960000, "payload length");
                Equal(frame.Payload[0], 0x11, "white left start");
                Equal(frame.Payload[479999], 0x11, "white left end");
                Equal(frame.Payload[480000], 0x11, "white right start");
                Equal(frame.Payload[959999], 0x11, "white right end");
            }
            using (FrameData frame = FrameEncoder.Encode(white, new FrameEdit(),
                FrameEncoder.ColorMode.Atkinson))
            {
                Equal(frame.Payload[0], 0x11, "Atkinson white left start");
                Equal(frame.Payload[959999], 0x11, "Atkinson white right end");
            }
        }
        using (var halves = new Bitmap(1200, 1600))
        {
            using (Graphics g = Graphics.FromImage(halves))
            {
                g.Clear(Color.Red);
                g.FillRectangle(Brushes.Blue, 600, 0, 600, 1600);
            }
            using (FrameData frame = FrameEncoder.Encode(halves))
            {
                Equal(frame.Payload[0], 0x33, "red left controller");
                Equal(frame.Payload[480000], 0x55, "blue right controller");
                using (Bitmap preview = FrameEncoder.DecodePreview(frame.Payload))
                {
                    Equal(preview.GetPixel(10, 10).ToArgb(), Color.Red.ToArgb(),
                          "decoded left controller");
                    Equal(preview.GetPixel(200, 10).ToArgb(), Color.Blue.ToArgb(),
                          "decoded right controller");
                }
            }
        }
        using (var sides = new Bitmap(1200, 1600))
        {
            using (Graphics g = Graphics.FromImage(sides))
            {
                g.Clear(Color.Red);
                g.FillRectangle(Brushes.Blue, 600, 0, 600, 1600);
            }
            using (FrameData left = FrameEncoder.Encode(sides,
                new FrameEdit { Zoom = 200, FocusX = 0 }))
            using (FrameData right = FrameEncoder.Encode(sides,
                new FrameEdit { Zoom = 200, FocusX = 100 }))
            {
                if (left.Payload[0] != 0x33 || right.Payload[0] != 0x55)
                    throw new Exception("Crop focus did not move the picture");
            }
        }
        Console.WriteLine("Encoder checks passed");
        return 0;
    }
}
