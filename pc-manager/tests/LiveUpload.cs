using System;
using System.Drawing;
using System.Threading;

internal static class LiveUpload
{
    public static int Main(string[] args)
    {
        string ip = args.Length > 0 ? args[0] : "192.168.1.45";
        using (var image = new Bitmap(1200, 1600))
        {
            using (Graphics g = Graphics.FromImage(image))
            {
                g.Clear(Color.White);
                Color[] bars = { Color.Black, Color.Yellow, Color.Red,
                                 Color.Blue, Color.Lime, Color.White };
                for (int i = 0; i < bars.Length; i++)
                    using (var brush = new SolidBrush(bars[i]))
                        g.FillRectangle(brush, i * 200, 300, 200, 800);
                using (var font = new Font("Arial", 60, FontStyle.Bold))
                {
                    g.DrawString("LAN MANAGER", font, Brushes.Black, 90, 120);
                    g.DrawString("1200 x 1600", font, Brushes.Black, 90, 1230);
                }
            }
            using (FrameData frame = FrameEncoder.Encode(image))
            {
                Console.WriteLine("Uploading {0} bytes", frame.Payload.Length);
                int job = FrameClient.Upload(ip, frame.Payload);
                Console.WriteLine("Accepted job {0}", job);
                DateTime deadline = DateTime.UtcNow.AddMinutes(2);
                while (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(3000);
                    FrameStatus status = FrameClient.GetStatus(ip);
                    Console.WriteLine("job={0} busy={1} last_ok={2}",
                                      status.Job, status.Busy, status.LastOk);
                    if (status.Job == job && !status.Busy)
                        return status.LastOk ? 0 : 2;
                }
                return 3;
            }
        }
    }
}
