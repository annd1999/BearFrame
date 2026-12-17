using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public sealed class FrameData : IDisposable
{
    public byte[] Payload { get; private set; }
    public Bitmap Preview { get; private set; }

    public FrameData(byte[] payload, Bitmap preview)
    {
        Payload = payload;
        Preview = preview;
    }

    public void Dispose()
    {
        if (Preview != null) Preview.Dispose();
        Preview = null;
        Payload = null;
    }
}

public sealed class FrameEdit
{
    public int Rotation;
    public int Zoom = 100;
    public int FocusX = 50;
    public int FocusY = 50;
    public bool ShowDate;
    public bool DateOnRight = true;

    public FrameEdit Copy()
    {
        return (FrameEdit)MemberwiseClone();
    }

    public static FrameEdit Load(string photo)
    {
        var edit = new FrameEdit();
        try
        {
            string[] values = File.ReadAllText(photo + ".frame-edit").Split(',');
            if (values.Length != 6) return edit;
            edit.Rotation = int.Parse(values[0]);
            edit.Zoom = int.Parse(values[1]);
            edit.FocusX = int.Parse(values[2]);
            edit.FocusY = int.Parse(values[3]);
            edit.ShowDate = values[4] == "1";
            edit.DateOnRight = values[5] == "1";
            return edit;
        }
        catch (IOException) { return new FrameEdit(); }
        catch (FormatException) { return new FrameEdit(); }
    }

    public void Save(string photo)
    {
        File.WriteAllText(photo + ".frame-edit", String.Join(",", new[] {
            Rotation.ToString(), Zoom.ToString(), FocusX.ToString(), FocusY.ToString(),
            ShowDate ? "1" : "0", DateOnRight ? "1" : "0" }));
    }
}

public static class FrameEncoder
{
    public enum ColorMode { FloydSteinberg, Atkinson }
    public const int Width = 1200;
    public const int Height = 1600;
    public const int PayloadLength = 960000;

    private static readonly Color[] Ink = {
        Color.FromArgb(0, 0, 0), Color.FromArgb(255, 255, 255),
        Color.FromArgb(255, 255, 0), Color.FromArgb(255, 0, 0),
        Color.FromArgb(0, 0, 255), Color.FromArgb(0, 255, 0)
    };
    private static readonly byte[] Codes = { 0, 1, 2, 3, 5, 6 };

    public static unsafe Bitmap DecodePreview(byte[] payload)
    {
        if (payload == null || payload.Length != PayloadLength)
            throw new ArgumentException("相框画面数据长度错误。", "payload");
        var preview = new Bitmap(300, 400, PixelFormat.Format24bppRgb);
        var colors = new Color[16];
        for (int i = 0; i < colors.Length; i++) colors[i] = Color.White;
        for (int i = 0; i < Codes.Length; i++) colors[Codes[i]] = Ink[i];
        var data = preview.LockBits(new Rectangle(0, 0, 300, 400),
                                    ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < 400; y++)
            {
                byte* row = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < 300; x++)
                {
                    int sx = x * 4, sy = y * 4;
                    int index = (sx < 600 ? 0 : 480000) + sy * 300 + (sx % 600) / 2;
                    int code = (payload[index] >> 4) & 15;
                    Color color = colors[code];
                    row[x * 3] = color.B;
                    row[x * 3 + 1] = color.G;
                    row[x * 3 + 2] = color.R;
                }
            }
        }
        finally { preview.UnlockBits(data); }
        return preview;
    }

    private static float Clamp(float value)
    {
        return value < 0 ? 0 : (value > 255 ? 255 : value);
    }

    private static void ApplyOrientation(Bitmap bitmap, Image original)
    {
        const int OrientationId = 0x0112;
        try
        {
            PropertyItem item = original.GetPropertyItem(OrientationId);
            if (item.Value == null || item.Value.Length < 2) return;
            int orientation = item.Value[0] | (item.Value[1] << 8);
            RotateFlipType flip = RotateFlipType.RotateNoneFlipNone;
            switch (orientation)
            {
                case 2: flip = RotateFlipType.RotateNoneFlipX; break;
                case 3: flip = RotateFlipType.Rotate180FlipNone; break;
                case 4: flip = RotateFlipType.Rotate180FlipX; break;
                case 5: flip = RotateFlipType.Rotate90FlipX; break;
                case 6: flip = RotateFlipType.Rotate90FlipNone; break;
                case 7: flip = RotateFlipType.Rotate270FlipX; break;
                case 8: flip = RotateFlipType.Rotate270FlipNone; break;
            }
            bitmap.RotateFlip(flip);
        }
        catch (ArgumentException) { }
    }

    public static FrameData Encode(Image source)
    {
        return Encode(source, new FrameEdit(), ColorMode.FloydSteinberg);
    }

    public static FrameData Encode(Image source, FrameEdit edit)
    {
        return Encode(source, edit, ColorMode.FloydSteinberg);
    }

    public static FrameData Encode(Image source, FrameEdit edit, ColorMode mode)
    {
        if (source == null || source.Width < 2 || source.Height < 2)
            throw new ArgumentException("请选择有效的图片。", "source");
        if (edit == null || edit.Zoom < 100 || edit.Zoom > 200 ||
            edit.FocusX < 0 || edit.FocusX > 100 || edit.FocusY < 0 ||
            edit.FocusY > 100 || edit.Rotation % 90 != 0)
            throw new ArgumentException("显示编辑设置无效。", "edit");

        using (var oriented = new Bitmap(source))
        {
            ApplyOrientation(oriented, source);
            if (oriented.Width > oriented.Height)
                oriented.RotateFlip(RotateFlipType.Rotate270FlipNone);
            int turns = ((edit.Rotation / 90) % 4 + 4) % 4;
            for (int i = 0; i < turns; i++)
                oriented.RotateFlip(RotateFlipType.Rotate90FlipNone);

            using (var canvas = new Bitmap(Width, Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    g.Clear(Color.White);
                    float scale = Math.Max((float)Width / oriented.Width,
                                           (float)Height / oriented.Height) * edit.Zoom / 100f;
                    float w = oriented.Width * scale;
                    float h = oriented.Height * scale;
                    float x = -(w - Width) * edit.FocusX / 100f;
                    float y = -(h - Height) * edit.FocusY / 100f;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(oriented, x, y, w, h);
                    if (edit.ShowDate)
                    {
                        string date = DateTime.Now.ToString("yyyy.MM.dd");
                        using (var font = new Font("Noto Serif SC", 42, FontStyle.Regular,
                                                   GraphicsUnit.Pixel))
                        {
                            SizeF size = g.MeasureString(date, font);
                            float dx = edit.DateOnRight ? Width - size.Width - 52 : 52;
                            float dy = Height - size.Height - 45;
                            using (var backdrop = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
                                g.FillRectangle(backdrop, dx - 18, dy - 8,
                                                size.Width + 36, size.Height + 16);
                            using (var brush = new SolidBrush(Color.FromArgb(30, 30, 30)))
                                g.DrawString(date, font, brush, dx, dy);
                        }
                    }
                }
                return DitherAndPack(canvas, mode);
            }
        }
    }

    private static unsafe FrameData DitherAndPack(Bitmap canvas, ColorMode mode)
    {
        var payload = new byte[PayloadLength];
        var preview = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
        Rectangle rect = new Rectangle(0, 0, Width, Height);
        BitmapData input = canvas.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        BitmapData output = preview.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            float[] current = new float[(Width + 3) * 3];
            float[] next = new float[(Width + 3) * 3];
            float[] second = new float[(Width + 3) * 3];
            for (int y = 0; y < Height; y++)
            {
                if(mode == ColorMode.FloydSteinberg) Array.Clear(next, 0, next.Length);
                byte* src = (byte*)input.Scan0 + y * input.Stride;
                byte* dst = (byte*)output.Scan0 + y * output.Stride;
                for (int x = 0; x < Width; x++)
                {
                    int p = x * 3;
                    float blue = src[p];
                    float green = src[p + 1];
                    float red = src[p + 2];
                    float luma = .299f * red + .587f * green + .114f * blue;
                    red = Clamp(luma + (red - luma) * 1.15f);
                    green = Clamp(luma + (green - luma) * 1.15f);
                    blue = Clamp(luma + (blue - luma) * 1.15f);
                    int e = (x + 1) * 3;
                    red = Clamp(red + current[e]);
                    green = Clamp(green + current[e + 1]);
                    blue = Clamp(blue + current[e + 2]);

                    int best = 0;
                    float nearest = float.MaxValue;
                    for (int i = 0; i < Ink.Length; i++)
                    {
                        float dr = red - Ink[i].R;
                        float dg = green - Ink[i].G;
                        float db = blue - Ink[i].B;
                        float distance = dr * dr + dg * dg + db * db;
                        if (distance < nearest) { nearest = distance; best = i; }
                    }
                    Color color = Ink[best];
                    dst[p] = color.B;
                    dst[p + 1] = color.G;
                    dst[p + 2] = color.R;
                    int binIndex = (x < 600 ? 0 : 480000) + y * 300 + (x % 600) / 2;
                    if ((x & 1) == 0) payload[binIndex] = (byte)(Codes[best] << 4);
                    else payload[binIndex] |= Codes[best];

                    float er = red - color.R;
                    float eg = green - color.G;
                    float eb = blue - color.B;
                    if(mode == ColorMode.Atkinson) {
                        float wr=er*.125f, wg=eg*.125f, wb=eb*.125f;
                        for(int dx=1;dx<=2;dx++) if(x+dx<Width) {
                            int n=e+dx*3; current[n]+=wr; current[n+1]+=wg; current[n+2]+=wb;
                        }
                        for(int dx=-1;dx<=1;dx++) if(x+dx>=0 && x+dx<Width) {
                            int n=e+dx*3; next[n]+=wr; next[n+1]+=wg; next[n+2]+=wb;
                        }
                        if(y+2<Height) { second[e]+=wr; second[e+1]+=wg; second[e+2]+=wb; }
                    } else {
                        current[e + 3] += er * .4375f;
                        current[e + 4] += eg * .4375f;
                        current[e + 5] += eb * .4375f;
                        next[e - 3] += er * .1875f;
                        next[e - 2] += eg * .1875f;
                        next[e - 1] += eb * .1875f;
                        next[e] += er * .3125f;
                        next[e + 1] += eg * .3125f;
                        next[e + 2] += eb * .3125f;
                        next[e + 3] += er * .0625f;
                        next[e + 4] += eg * .0625f;
                        next[e + 5] += eb * .0625f;
                    }
                }
                float[] tmp = current;
                current = next;
                next = mode == ColorMode.Atkinson ? second : tmp;
                if(mode == ColorMode.Atkinson) { second = tmp; Array.Clear(second, 0, second.Length); }
            }
        }
        finally
        {
            canvas.UnlockBits(input);
            preview.UnlockBits(output);
        }
        return new FrameData(payload, preview);
    }
}
