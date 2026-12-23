using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mt625Tester;

public sealed class PortInfo
{
    public string PortName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    public override string ToString()
    {
        if (string.IsNullOrEmpty(Description))
            return PortName;
        return PortName + " — " + Description;
    }
}

public sealed class PortScanHit
{
    public string PortName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool FoundMt625 { get; set; }
    public string VersionText { get; set; } = string.Empty;
    public bool CardPresent { get; set; }
    public string Note { get; set; } = string.Empty;
}

public static class PortDiscovery
{
    private static readonly Regex ComRegex = new Regex(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<PortInfo> GetPorts()
    {
        Dictionary<string, string> descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'"))
            {
                foreach (ManagementBaseObject obj in searcher.Get())
                {
                    string name = obj["Name"] as string ?? string.Empty;
                    Match m = ComRegex.Match(name);
                    if (m.Success)
                    {
                        string com = m.Groups[1].Value.ToUpperInvariant();
                        string desc = name.Replace("(" + m.Groups[1].Value + ")", string.Empty).Trim();
                        descriptions[com] = desc;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("PortDiscovery", "WMI PnP lookup failed: " + ex.Message);
        }

        string[] rawNames;
        try
        {
            rawNames = SerialPort.GetPortNames();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("PortDiscovery", "GetPortNames failed: " + ex.Message);
            rawNames = new string[0];
        }

        HashSet<string> unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<PortInfo> list = new List<PortInfo>();
        for (int i = 0; i < rawNames.Length; i++)
        {
            string norm = Win32SerialTransport.NormalizeDisplayPort(rawNames[i]);
            if (unique.Add(norm))
            {
                descriptions.TryGetValue(norm, out string? desc);
                list.Add(new PortInfo { PortName = norm, Description = desc ?? string.Empty });
            }
        }

        foreach (KeyValuePair<string, string> kv in descriptions)
        {
            if (unique.Add(kv.Key))
                list.Add(new PortInfo { PortName = kv.Key, Description = kv.Value });
        }

        list.Sort((a, b) => ExtractComNumber(a.PortName).CompareTo(ExtractComNumber(b.PortName)));
        return list;
    }

    private static int ExtractComNumber(string port)
    {
        if (port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(port.Substring(3), out int n))
        {
            return n;
        }
        return int.MaxValue;
    }

    public static List<PortScanHit> ScanForMt625(int baudRate, int probeTimeoutMs, Action<string>? onProgress, CancellationToken ct)
    {
        List<PortInfo> ports = GetPorts();
        List<PortScanHit> hits = new List<PortScanHit>();

        foreach (PortInfo p in ports)
        {
            if (ct.IsCancellationRequested)
                break;

            if (onProgress != null)
                onProgress("Проверка " + p.PortName + "...");

            PortScanHit hit = new PortScanHit
            {
                PortName = p.PortName,
                Description = p.Description
            };

            try
            {
                using (Win32SerialTransport tr = new Win32SerialTransport())
                using (Mt625Client client = new Mt625Client(tr))
                {
                    client.AutoReopenEnabled = false;
                    client.LogRawFrames = false;
                    client.Open(p.PortName, baudRate, probeTimeoutMs);

                    VersionResult vr = client.GetVersion(probeTimeoutMs);
                    CardPresenceResult cp = client.GetCard(probeTimeoutMs);

                    if (vr.Success || cp.Success)
                    {
                        hit.FoundMt625 = true;
                        hit.VersionText = vr.Success ? vr.VersionText : string.Empty;
                        hit.CardPresent = cp.Success && cp.CardPresent;
                        hit.Note = "MT625 найден";
                    }
                    else
                    {
                        hit.Note = "Нет ответа MT625 (" + cp.Status + ")";
                    }
                }
            }
            catch (Exception ex)
            {
                hit.Note = "Недоступен: " + ex.Message;
            }

            hits.Add(hit);
        }

        return hits;
    }
}
