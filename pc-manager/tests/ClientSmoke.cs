using System;

internal static class ClientSmoke
{
    public static int Main(string[] args)
    {
        string ip = args.Length > 0 ? args[0] : "192.168.1.45";
        FrameStatus status = FrameClient.GetStatus(ip);
        Console.WriteLine("job={0} busy={1} last_ok={2}",
                          status.Job, status.Busy, status.LastOk);
        return 0;
    }
}
