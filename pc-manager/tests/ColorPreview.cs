using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

internal static class ColorPreview
{
    public static int Main(string[] args)
    {
        if (args.Length != 2) {
            Console.Error.WriteLine("Usage: ColorPreview <image> <output-dir>");
            return 2;
        }
        Directory.CreateDirectory(args[1]);
        using (Image source = Image.FromFile(args[0]))
        using (FrameData fs = FrameEncoder.Encode(source, new FrameEdit(),
                   FrameEncoder.ColorMode.FloydSteinberg))
        using (FrameData at = FrameEncoder.Encode(source, new FrameEdit(),
                   FrameEncoder.ColorMode.Atkinson))
        using (var comparison = new Bitmap(1200, 830))
        using (Graphics g = Graphics.FromImage(comparison)) {
            fs.Preview.Save(Path.Combine(args[1], "floyd-steinberg.png"), ImageFormat.Png);
            at.Preview.Save(Path.Combine(args[1], "atkinson.png"), ImageFormat.Png);
            g.Clear(Color.White);
            using (Font font = new Font("Arial", 22, FontStyle.Bold)) {
                g.DrawString("Floyd-Steinberg", font, Brushes.Black, 20, 8);
                g.DrawString("Atkinson", font, Brushes.Black, 620, 8);
            }
            g.DrawImage(fs.Preview, new Rectangle(0, 40, 600, 800));
            g.DrawImage(at.Preview, new Rectangle(600, 40, 600, 800));
            comparison.Save(Path.Combine(args[1], "comparison.png"), ImageFormat.Png);
            Console.WriteLine("Pixel differences: " + CountDifferences(fs.Payload, at.Payload));
        }
        return 0;
    }

    private static long CountDifferences(byte[] a, byte[] b)
    {
        long count = 0;
        for (int i = 0; i < a.Length; i++) {
            if ((a[i] & 0xf0) != (b[i] & 0xf0)) count++;
            if ((a[i] & 0x0f) != (b[i] & 0x0f)) count++;
        }
        return count;
    }
}
