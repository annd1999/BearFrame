using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

public sealed class FrameStatus
{
    public int Job;
    public int FrameRevision;
    public bool Busy;
    public bool LastOk;
    public int PlanCount;
    public bool PlanEnabled;
    public int CurrentSlot;
    public int IntervalSeconds;
    public int LastError;
    public bool ClockReady;
    public int Phase;
    public int RefreshElapsedSeconds;
    public bool AudioReady;
    public bool AudioAvailable;
    public bool AudioPlaying;
    public bool AudioPaused;
    public bool AudioLoop;
    public int AudioVolume;
    public int AudioFormat;
    public int AudioPosition;
    public int AudioError;
    public bool PomoRunning;
    public bool PomoPaused;
    public bool PomoResting;
    public int PomoRemaining;
    public int PomoDone;
    public int PomoCycles;
    public int PomoFocus;
    public int PomoRest;
    public int PomoVolume;
    public int ColorMode;
}

public sealed class FrameStorage
{
    public long TotalBytes;
    public long FreeBytes;
    public bool Sd;
}

public static class FrameClient
{
    public static string Discover(string preferred)
    {
        if (!String.IsNullOrWhiteSpace(preferred)) {
            try { GetStatus(preferred); return preferred; } catch { }
        }
        byte[] probe=Encoding.ASCII.GetBytes("DOUGLONG_DISCOVER_V1");
        using(var udp=new UdpClient(new IPEndPoint(IPAddress.Any,0))) {
            udp.EnableBroadcast=true;
            udp.Client.ReceiveTimeout=250;
            var destinations=new HashSet<string> { "255.255.255.255" };
            foreach(NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces()) {
                if(adapter.OperationalStatus!=OperationalStatus.Up) continue;
                foreach(UnicastIPAddressInformation address in
                    adapter.GetIPProperties().UnicastAddresses) {
                    if(address.Address.AddressFamily!=AddressFamily.InterNetwork ||
                       address.IPv4Mask==null) continue;
                    byte[] ip=address.Address.GetAddressBytes();
                    byte[] mask=address.IPv4Mask.GetAddressBytes();
                    byte[] broadcast=new byte[4];
                    for(int i=0;i<4;i++) broadcast[i]=(byte)(ip[i]|~mask[i]);
                    destinations.Add(new IPAddress(broadcast).ToString());
                }
            }
            DateTime end=DateTime.UtcNow.AddMilliseconds(3200);
            DateTime nextSend=DateTime.MinValue;
            while(DateTime.UtcNow<end) try {
                if(DateTime.UtcNow>=nextSend) {
                    foreach(string destination in destinations) try {
                        udp.Send(probe,probe.Length,
                            new IPEndPoint(IPAddress.Parse(destination),32323));
                    } catch(SocketException) { }
                    nextSend=DateTime.UtcNow.AddMilliseconds(650);
                }
                IPEndPoint sender=new IPEndPoint(IPAddress.Any,0);
                byte[] reply=udp.Receive(ref sender);
                if(Encoding.ASCII.GetString(reply)!="DOUGLONG_FRAME_V1") continue;
                string candidate=sender.Address.ToString();
                try { GetStatus(candidate); return candidate; } catch { }
            } catch(SocketException ex) {
                if(ex.SocketErrorCode!=SocketError.TimedOut) break;
            }
        }
        return null;
    }
    private static string BaseUrl(string ip)
    {
        IPAddress parsed;
        if (!IPAddress.TryParse(ip, out parsed) || parsed.AddressFamily !=
            System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("相框地址不可用，请重新查找设备。", "ip");
        return "http://" + ip;
    }

    private static string ReadResponse(HttpWebResponse response)
    {
        using (Stream stream = response.GetResponseStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            return reader.ReadToEnd();
    }

    private static int Number(string json, string key)
    {
        Match match = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(\\d+)");
        if (!match.Success) throw new InvalidDataException("相框返回了无法识别的状态。");
        return int.Parse(match.Groups[1].Value);
    }

    private static bool Flag(string json, string key)
    {
        Match match = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(true|false)");
        if (!match.Success) throw new InvalidDataException("相框返回了无法识别的状态。");
        return match.Groups[1].Value == "true";
    }

    private static int OptionalNumber(string json, string key, int fallback = 0)
    {
        Match match = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : fallback;
    }

    private static long LongNumber(string json, string key)
    {
        Match match = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(\\d+)");
        if (!match.Success) throw new InvalidDataException("相框返回了无法识别的存储信息。");
        return long.Parse(match.Groups[1].Value);
    }

    private static bool OptionalFlag(string json, string key)
    {
        Match match = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(true|false)");
        return match.Success && match.Groups[1].Value == "true";
    }

    public static FrameStatus GetStatus(string ip)
    {
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + "/api/status");
        request.Timeout = 5000;
        request.ReadWriteTimeout = 5000;
        request.Proxy = null;
        using (var response = (HttpWebResponse)request.GetResponse())
        {
            string json = ReadResponse(response);
            if (!json.Contains("OSPTEK-EPD-709"))
                throw new InvalidDataException("找到的设备不是相框，请重新查找设备。");
            return new FrameStatus {
                Job = Number(json, "job"),
                FrameRevision = OptionalNumber(json, "frame_revision"),
                Busy = Flag(json, "busy"),
                LastOk = Flag(json, "last_ok"),
                PlanCount = OptionalNumber(json, "plan_count"),
                PlanEnabled = OptionalFlag(json, "plan_enabled"),
                CurrentSlot = OptionalNumber(json, "current_slot", -1),
                IntervalSeconds = OptionalNumber(json, "interval_seconds"),
                LastError = OptionalNumber(json, "last_error"),
                ClockReady = OptionalFlag(json, "clock_ready"),
                Phase = OptionalNumber(json, "phase"),
                RefreshElapsedSeconds = OptionalNumber(json, "refresh_elapsed_seconds"),
                AudioReady = OptionalFlag(json, "audio_ready"),
                AudioAvailable = OptionalFlag(json, "audio_available"),
                AudioPlaying = OptionalFlag(json, "audio_playing"),
                AudioPaused = OptionalFlag(json, "audio_paused"),
                AudioLoop = OptionalFlag(json, "audio_loop"),
                AudioVolume = OptionalNumber(json, "audio_volume", 35),
                AudioFormat = OptionalNumber(json, "audio_format"),
                AudioPosition = OptionalNumber(json, "audio_position"),
                AudioError = OptionalNumber(json, "audio_error"),
                PomoRunning = OptionalFlag(json, "pomo_running"),
                PomoPaused = OptionalFlag(json, "pomo_paused"),
                PomoResting = OptionalFlag(json, "pomo_resting"),
                PomoRemaining = OptionalNumber(json, "pomo_remaining"),
                PomoDone = OptionalNumber(json, "pomo_done"),
                PomoCycles = OptionalNumber(json, "pomo_cycles", 4),
                PomoFocus = OptionalNumber(json, "pomo_focus", 25),
                PomoRest = OptionalNumber(json, "pomo_rest", 5),
                PomoVolume = OptionalNumber(json, "pomo_volume", 45),
                ColorMode = OptionalNumber(json, "color_mode")
            };
        }
    }

    public static byte[] GetCurrentFrame(string ip)
    {
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + "/api/frame");
        request.Timeout = 15000;
        request.ReadWriteTimeout = 15000;
        request.Proxy = null;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (Stream stream = response.GetResponseStream())
        {
            var payload = new byte[FrameEncoder.PayloadLength];
            int offset = 0;
            while (offset < payload.Length)
            {
                int count = stream.Read(payload, offset, payload.Length - offset);
                if (count == 0) throw new InvalidDataException("相框画面传输不完整。");
                offset += count;
            }
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("相框画面数据长度错误。");
            return payload;
        }
    }

    public static WifiNetwork[] ScanWifi(string ip)
    {
        var request=(HttpWebRequest)WebRequest.Create(BaseUrl(ip)+"/api/wifi/scan");
        request.Timeout=40000; request.ReadWriteTimeout=40000; request.Proxy=null;
        using(var response=(HttpWebResponse)request.GetResponse())
            return WifiProvisioner.ParseScanResponse(ReadResponse(response));
    }

    public static void ConnectWifi(string ip, string ssid, string password)
    {
        byte[] name=Encoding.UTF8.GetBytes(ssid ?? "");
        byte[] secret=Encoding.UTF8.GetBytes(password ?? "");
        if(name.Length<1 || name.Length>32 || secret.Length>63 ||
           (secret.Length>0 && secret.Length<8))
            throw new ArgumentException("Wi-Fi 名称或密码长度无效。");
        byte[] body=new byte[2+name.Length+secret.Length];
        body[0]=(byte)name.Length; body[1]=(byte)secret.Length;
        Buffer.BlockCopy(name,0,body,2,name.Length);
        Buffer.BlockCopy(secret,0,body,2+name.Length,secret.Length);
        Post(ip,"/api/wifi/connect",body);
        Array.Clear(body,0,body.Length);
        Array.Clear(secret,0,secret.Length);
    }

    public static void SetColorMode(string ip, FrameEncoder.ColorMode mode)
    {
        var request=(HttpWebRequest)WebRequest.Create(BaseUrl(ip)+"/api/color-mode");
        request.Method="POST"; request.ContentType="text/plain";
        request.ContentLength=1; request.Timeout=5000; request.Proxy=null;
        using(Stream stream=request.GetRequestStream())
            stream.WriteByte(mode==FrameEncoder.ColorMode.Atkinson?(byte)'1':(byte)'0');
        using(var response=(HttpWebResponse)request.GetResponse()) { }
    }

    public static int Upload(string ip, byte[] payload)
    {
        if (payload == null || payload.Length != FrameEncoder.PayloadLength)
            throw new ArgumentException("图片数据长度错误。");
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + "/api/display");
        request.Method = "POST";
        request.ContentType = "application/octet-stream";
        request.ContentLength = payload.Length;
        request.Timeout = 30000;
        request.ReadWriteTimeout = 30000;
        request.Proxy = null;
        using (Stream stream = request.GetRequestStream())
            stream.Write(payload, 0, payload.Length);
        using (var response = (HttpWebResponse)request.GetResponse())
        {
            if (response.StatusCode != HttpStatusCode.Accepted)
                throw new InvalidDataException("相框没有接受图片。");
            return Number(ReadResponse(response), "job");
        }
    }

    private static void Post(string ip, string endpoint, byte[] payload, string slot = null)
    {
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + endpoint);
        request.Method = "POST";
        request.ContentType = "application/octet-stream";
        request.ContentLength = payload.Length;
        request.Timeout = 120000;
        request.ReadWriteTimeout = 120000;
        request.Proxy = null;
        if (slot != null) request.Headers.Add("X-Photo-Slot", slot);
        using (Stream stream = request.GetRequestStream())
            stream.Write(payload, 0, payload.Length);
        using (var response = (HttpWebResponse)request.GetResponse())
            ReadResponse(response);
    }

    public static void SavePhoto(string ip, int slot, byte[] payload)
    {
        if (slot < 0 || slot >= 32 || payload == null ||
            payload.Length != FrameEncoder.PayloadLength)
            throw new ArgumentException("相框照片编号或图片数据无效。");
        Post(ip, "/api/photo", payload, slot.ToString());
    }

    public static void SavePlan(string ip, int count, int intervalSeconds,
                                bool shuffle, int startHour, int endHour, bool enabled)
    {
        if (count < 0 || count > 32 || intervalSeconds < 60 ||
            intervalSeconds > 65535 || startHour < 0 || startHour > 23 ||
            endHour < 0 || endHour > 23)
            throw new ArgumentException("播放计划设置无效。");
        byte[] data = { (byte)count, (byte)(shuffle ? 1 : 0),
            (byte)intervalSeconds, (byte)(intervalSeconds >> 8),
            (byte)startHour, (byte)endHour, (byte)(enabled ? 1 : 0), 0 };
        Post(ip, "/api/plan", data);
    }

    public static void Next(string ip)
    {
        Post(ip, "/api/next", new byte[0]);
    }

    public static FrameStorage GetStorage(string ip)
    {
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + "/api/storage");
        request.Timeout = 30000;
        request.ReadWriteTimeout = 30000;
        request.Proxy = null;
        using (var response = (HttpWebResponse)request.GetResponse())
        {
            string json = ReadResponse(response);
            return new FrameStorage { TotalBytes = LongNumber(json, "total_bytes"),
                FreeBytes = LongNumber(json, "free_bytes"),
                Sd = OptionalFlag(json, "sd") };
        }
    }

    public static void UploadAudio(string ip, string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string format = extension == ".mp3" ? "mp3" :
                        extension == ".wav" ? "wav" : null;
        if (format == null) throw new ArgumentException("请选择 MP3 或 WAV 文件。");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length < 44 || file.Length > 12 * 1024 * 1024)
            throw new ArgumentException("音乐文件需小于 12 MB。");
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(ip) + "/api/audio");
        request.Method = "POST";
        request.ContentType = "application/octet-stream";
        request.ContentLength = file.Length;
        request.Headers.Add("X-Audio-Format", format);
        request.Timeout = 300000;
        request.ReadWriteTimeout = 300000;
        request.Proxy = null;
        using (var input = File.OpenRead(path))
        using (var output = request.GetRequestStream())
            input.CopyTo(output);
        using (var response = (HttpWebResponse)request.GetResponse())
            ReadResponse(response);
    }

    public static void ControlAudio(string ip, int action, int volume, bool loop)
    {
        if (action < 0 || action > 4 || volume < 0 || volume > 100)
            throw new ArgumentException("音乐控制设置无效。");
        Post(ip, "/api/audio/control", new byte[] {
            (byte)action, (byte)volume, (byte)(loop ? 1 : 0) });
    }

    public static void ControlPomodoro(string ip, int action, int focusMinutes,
                                       int restMinutes, int cycles, int volume)
    {
        if (action < 0 || action > 5 || focusMinutes < 1 || focusMinutes > 180 ||
            restMinutes < 1 || restMinutes > 60 || cycles < 0 || cycles > 12 ||
            volume < 0 || volume > 100)
            throw new ArgumentException("番茄钟设置无效。");
        Post(ip, "/api/pomodoro/control", new byte[] {
            (byte)action, (byte)focusMinutes, (byte)(focusMinutes >> 8),
            (byte)restMinutes, (byte)(restMinutes >> 8),
            (byte)cycles, (byte)volume });
    }
}
