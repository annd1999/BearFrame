using System;
using System.IO.Ports;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

public sealed class WifiNetwork
{
    public string Name { get; private set; }
    public int Rssi { get; private set; }
    public bool RequiresPassword { get; private set; }

    public WifiNetwork(string name, int rssi, bool requiresPassword)
    {
        Name = name;
        Rssi = rssi;
        RequiresPassword = requiresPassword;
    }

    public override string ToString()
    {
        string signal = Rssi >= -60 ? "强" : (Rssi >= -75 ? "中" : "弱");
        return Name + "   ·   信号" + signal + (RequiresPassword ? "   ·   需密码" : "   ·   无密码");
    }
}

public static class WifiProvisioner
{
    public static string[] Ports() { return SerialPort.GetPortNames(); }

    public static string FindFramePort()
    {
        foreach(string name in Ports())
        {
            try {
                using(var port=new SerialPort(name,115200)) {
                    port.DtrEnable=false; port.RtsEnable=false;
                    port.ReadTimeout=200; port.WriteTimeout=1000;
                    port.Open(); port.DiscardInBuffer();
                    port.Write("WIFI PING\n");
                    WaitFor(port,"WIFI READY",1200);
                    return name;
                }
            } catch(UnauthorizedAccessException) { }
              catch(System.IO.IOException) { }
              catch(TimeoutException) { }
              catch(InvalidOperationException) { }
        }
        return null;
    }

    public static string CurrentIp(string portName)
    {
        using(var port=OpenReady(portName)) {
            port.DiscardInBuffer();
            port.Write("WIFI STATUS\n");
            string response=WaitFor(port,"WIFI STATUS",2000);
            Match match=Regex.Match(response,@"WIFI STATUS IP=(\d+\.\d+\.\d+\.\d+)");
            return match.Success?match.Groups[1].Value:null;
        }
    }

    public static WifiNetwork[] Scan(string portName)
    {
        using (var port = OpenReady(portName))
        {
            port.DiscardInBuffer();
            port.Write("WIFI SCAN\n");
            DateTime deadline = DateTime.UtcNow.AddSeconds(35);
            var output = new StringBuilder();
            while (DateTime.UtcNow < deadline)
            {
                output.Append(port.ReadExisting());
                string text = output.ToString();
                if (text.Contains("WIFI ERROR not_ready"))
                    throw new InvalidOperationException("相框正在启动 Wi-Fi，请稍后再搜索。");
                if (text.Contains("WIFI ERROR "))
                    throw new InvalidOperationException("相框搜索 Wi-Fi 失败，请重试。");
                if (text.Contains("WIFI SCAN END"))
                    return ParseScanResponse(text);
                if (!text.Contains("WIFI SCAN BEGIN") &&
                    DateTime.UtcNow > deadline.AddSeconds(-31))
                    throw new InvalidOperationException("相框固件未返回网络列表，请更新固件。");
                Thread.Sleep(100);
            }
            throw new TimeoutException("搜索 Wi-Fi 超时，请重试。");
        }
    }

    public static WifiNetwork[] ParseScanResponse(string response)
    {
        if (response == null || !response.Contains("WIFI SCAN BEGIN") ||
            !response.Contains("WIFI SCAN END"))
            throw new FormatException("网络列表不完整。");
        var found = new Dictionary<string, WifiNetwork>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(response,
            @"^WIFI AP ([0-9a-fA-F]{2,64}):(-?\d{1,3}):([01])\r*$",
            RegexOptions.Multiline))
        {
            string hex = match.Groups[1].Value;
            if ((hex.Length & 1) != 0) continue;
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            string name = Encoding.UTF8.GetString(bytes);
            if (name.Length == 0) continue;
            int rssi = int.Parse(match.Groups[2].Value);
            var network = new WifiNetwork(name, rssi, match.Groups[3].Value == "1");
            WifiNetwork previous;
            if (!found.TryGetValue(name, out previous) || rssi > previous.Rssi)
                found[name] = network;
        }
        return found.Values.OrderByDescending(x => x.Rssi)
            .ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }

    public static string Configure(string portName, string ssid, string password)
    {
        byte[] name = Encoding.UTF8.GetBytes(ssid ?? "");
        byte[] secret = Encoding.UTF8.GetBytes(password ?? "");
        if (name.Length < 1 || name.Length > 32 || Array.IndexOf(name, (byte)0) >= 0)
            throw new ArgumentException("Wi-Fi 名称须为 1–32 个 UTF-8 字节。");
        if ((secret.Length != 0 && (secret.Length < 8 || secret.Length > 63)) ||
            Array.IndexOf(secret, (byte)0) >= 0)
            throw new ArgumentException("Wi-Fi 密码须为空或 8–63 个 UTF-8 字节。");
        using (var port = OpenReady(portName))
        {
            port.DiscardInBuffer();
            port.Write("WIFI SET " + Hex(name) + ":" + Hex(secret) + "\n");
            string result = WaitFor(port, "WIFI SAVED", 10000);
            return WaitForIp(port, result);
        }
    }

    private static SerialPort OpenReady(string portName)
    {
        if (String.IsNullOrWhiteSpace(portName)) throw new ArgumentException("未找到相框连接线。");
        var port = new SerialPort(portName, 115200);
        try
        {
            port.DtrEnable = false;
            port.RtsEnable = false;
            port.ReadTimeout = 200;
            port.WriteTimeout = 2000;
            port.Open();
            bool ready = false;
            for (int i = 0; i < 20 && !ready; i++)
            {
                port.Write("WIFI PING\n");
                try { WaitFor(port, "WIFI READY", 1000); ready = true; }
                catch (TimeoutException) { }
            }
            if (!ready) throw new TimeoutException("相框没有回应，请检查电源和连接线。");
            return port;
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    private static string Hex(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length * 2);
        foreach (byte value in bytes) builder.Append(value.ToString("x2"));
        return builder.ToString();
    }

    private static string WaitFor(SerialPort port, string marker, int timeoutMs)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var text = new StringBuilder();
        while (DateTime.UtcNow < deadline)
        {
            try { text.Append(port.ReadExisting()); }
            catch (TimeoutException) { }
            string output = text.ToString();
            if (output.Contains("WIFI ERROR ")) throw new InvalidOperationException(output);
            if (output.Contains(marker)) return output;
            if (text.Length > 8192) text.Remove(0, text.Length - 4096);
            Thread.Sleep(100);
        }
        throw new TimeoutException("相框暂时没有回应，请稍后重试。");
    }

    private static string WaitForIp(SerialPort port, string initial)
    {
        DateTime deadline = DateTime.UtcNow.AddMinutes(2);
        var output = new StringBuilder(initial);
        var pattern = new Regex(@"LAN Wi-Fi connected, IP=(\d+\.\d+\.\d+\.\d+)");
        var statusPattern = new Regex(@"WIFI STATUS IP=(\d+\.\d+\.\d+\.\d+)");
        DateTime nextStatus = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            output.Append(port.ReadExisting());
            string text = output.ToString();
            Match match = pattern.Match(text);
            if (match.Success) return match.Groups[1].Value;
            if (text.Contains("WIFI ERROR ")) throw new InvalidOperationException(text);
            if (DateTime.UtcNow >= nextStatus) {
                port.Write("WIFI STATUS\n");
                nextStatus = DateTime.UtcNow.AddSeconds(2);
            }
            match = statusPattern.Match(text);
            if (match.Success) return match.Groups[1].Value;
            if (output.Length > 8192) output.Remove(0, output.Length - 4096);
            Thread.Sleep(100);
        }
        throw new TimeoutException("Wi-Fi 已保存，但等待相框连接网络超时。");
    }
}
