using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace Mt625Tester;

public static class CliRunner
{
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;
    private const uint FILE_TYPE_UNKNOWN = 0x0000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    private static void EnsureConsole()
    {
        IntPtr stdOut = GetStdHandle(STD_OUTPUT_HANDLE);
        bool redirected = stdOut != IntPtr.Zero && stdOut != new IntPtr(-1) && GetFileType(stdOut) != FILE_TYPE_UNKNOWN;
        if (!redirected)
        {
            if (AttachConsole(-1))
            {
                try
                {
                    SafeFileHandle conOut = CreateFile("CONOUT$", GENERIC_WRITE, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (!conOut.IsInvalid)
                    {
                        FileStream fs = new FileStream(conOut, FileAccess.Write);
                        StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                        Console.SetOut(sw);
                        Console.SetError(sw);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("CliRunner", "AttachConsole CONOUT$ failed: " + ex.Message);
                }
            }
        }
        else
        {
            try
            {
                UTF8Encoding utf8 = new UTF8Encoding(false);
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
                Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CliRunner", "UTF-8 stdout setup failed: " + ex.Message);
            }
        }
    }

    public static int Run(string[] args)
    {
        EnsureConsole();

        Dictionary<string, string?> opts = ParseArgs(args);
        if (opts.ContainsKey("help") || opts.ContainsKey("h") || opts.ContainsKey("?"))
        {
            PrintHelp();
            return 0;
        }

        if (opts.ContainsKey("gui-screenshot"))
        {
            string? path = opts["gui-screenshot"];
            if (string.IsNullOrWhiteSpace(path))
            {
                Console.Error.WriteLine("Укажите путь: --gui-screenshot <path.png>");
                return 2;
            }
            int tab = GetInt(opts, "tab", 0);
            bool useMock = opts.ContainsKey("mock");
            bool legacy = opts.ContainsKey("mock-legacy");
            RunScreenshotMode(path!, tab, useMock, legacy);
            Console.WriteLine("Скриншот сохранён: " + path);
            return 0;
        }

        bool json = opts.ContainsKey("json");

        try
        {
            if (opts.ContainsKey("self-test"))
                return RunSelfTest(json);

            if (opts.ContainsKey("list-ports"))
                return RunListPorts(json);

            if (opts.ContainsKey("scan"))
                return RunScan(opts, json);

            bool mock = opts.ContainsKey("mock");
            bool mockLegacy = opts.ContainsKey("mock-legacy");
            string? port = opts.ContainsKey("port") ? opts["port"] : (mock ? "MOCK" : null);
            int baud = GetInt(opts, "baud", 115200);
            int timeout = GetInt(opts, "timeout", 300);
            bool autoReopen = opts.ContainsKey("auto-reopen");

            if (!opts.ContainsKey("check") &&
                !opts.ContainsKey("poll") &&
                !opts.ContainsKey("read-sector") &&
                !opts.ContainsKey("stress") &&
                !opts.ContainsKey("write-block") &&
                !opts.ContainsKey("write-sector") &&
                !opts.ContainsKey("write-key"))
            {
                Console.Error.WriteLine("Не указана команда. Используйте --help.");
                return 2;
            }

            if (!mock && string.IsNullOrWhiteSpace(port))
            {
                Console.Error.WriteLine("Укажите --port <COMx> или --mock.");
                return 2;
            }

            // Проверка предохранителя --yes ДО открытия порта
            if ((opts.ContainsKey("write-block") || opts.ContainsKey("write-sector") || opts.ContainsKey("write-key")) &&
                !opts.ContainsKey("yes"))
            {
                Console.Error.WriteLine("ОТКАЗ: команды записи (--write-block / --write-sector / --write-key) требуют явного флага --yes.");
                return 2;
            }

            using (ISerialTransport transport = CreateTransport(mock, mockLegacy, opts))
            using (Mt625Client client = new Mt625Client(transport))
            {
                client.AutoReopenEnabled = autoReopen;
                client.LogRawFrames = opts.ContainsKey("verbose");
                if (opts.ContainsKey("verbose"))
                    client.OnLog += e => Console.Error.WriteLine("[" + e.Level + "] " + e.Text);

                client.Open(port!, baud, timeout);

                if (opts.ContainsKey("check"))
                    return RunCheck(client, json);

                if (opts.ContainsKey("poll"))
                    return RunPoll(client, opts, json);

                if (opts.ContainsKey("read-sector"))
                    return RunReadSector(client, opts, json);

                if (opts.ContainsKey("stress"))
                    return RunStress(client, opts, json);

                if (opts.ContainsKey("write-block"))
                    return RunWriteBlock(client, opts, json);

                if (opts.ContainsKey("write-sector"))
                    return RunWriteSector(client, opts, json);

                if (opts.ContainsKey("write-key"))
                    return RunWriteKey(client, opts, json);
            }

            return 0;
        }
        catch (Exception ex)
        {
            AppLogger.Error("CLI", ex.ToString());
            if (json)
                Console.WriteLine("{\"ok\":false,\"error\":\"" + JsonEscape(ex.Message) + "\"}");
            else
                Console.Error.WriteLine("ОШИБКА: " + ex.Message);
            return 1;
        }
    }

    private static ISerialTransport CreateTransport(bool mock, bool mockLegacy, Dictionary<string, string?> opts)
    {
        if (!mock)
            return new Win32SerialTransport();

        MockMt625Transport m = new MockMt625Transport { LegacyFirmware = mockLegacy };
        if (opts.ContainsKey("mock-uid") && !string.IsNullOrWhiteSpace(opts["mock-uid"]))
            m.SetUid(Mt625Protocol.ParseHex(opts["mock-uid"]!, 0));
        if (opts.ContainsKey("mock-no-card"))
            m.CardPresent = false;
        return m;
    }

    private static void RunScreenshotMode(string path, int tabIndex, bool useMock, bool legacy)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (MainForm form = new MainForm(startInMock: useMock, mockLegacy: legacy))
        {
            form.Shown += (s, e) =>
            {
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 250 };
                t.Tick += (s2, e2) =>
                {
                    t.Stop();
                    t.Dispose();
                    try
                    {
                        form.CaptureScreenshot(path, tabIndex);
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                t.Start();
            };
            Application.Run(form);
        }
    }

    private static int RunListPorts(bool json)
    {
        List<PortInfo> ports = PortDiscovery.GetPorts();
        if (json)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < ports.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"port\":\"").Append(JsonEscape(ports[i].PortName))
                  .Append("\",\"description\":\"").Append(JsonEscape(ports[i].Description)).Append("\"}");
            }
            sb.Append(']');
            Console.WriteLine(sb.ToString());
        }
        else if (ports.Count == 0)
        {
            Console.WriteLine("COM-порты не найдены.");
        }
        else
        {
            foreach (PortInfo p in ports)
                Console.WriteLine(p.ToString());
        }
        return 0;
    }

    private static int RunScan(Dictionary<string, string?> opts, bool json)
    {
        int baud = GetInt(opts, "baud", 115200);
        int timeout = GetInt(opts, "timeout", 250);
        List<PortScanHit> hits = PortDiscovery.ScanForMt625(baud, timeout, null, CancellationToken.None);
        if (json)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < hits.Count; i++)
            {
                PortScanHit h = hits[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"port\":\"").Append(JsonEscape(h.PortName))
                  .Append("\",\"found\":").Append(h.FoundMt625 ? "true" : "false")
                  .Append(",\"version\":\"").Append(JsonEscape(h.VersionText))
                  .Append("\",\"cardPresent\":").Append(h.CardPresent ? "true" : "false")
                  .Append(",\"note\":\"").Append(JsonEscape(h.Note)).Append("\"}");
            }
            sb.Append(']');
            Console.WriteLine(sb.ToString());
        }
        else
        {
            foreach (PortScanHit h in hits)
                Console.WriteLine(h.PortName + " (" + h.Description + "): " + h.Note + (h.FoundMt625 ? " | FW=" + h.VersionText + " | Card=" + h.CardPresent : ""));
        }
        return 0;
    }

    private static int RunCheck(Mt625Client client, bool json)
    {
        VersionResult vr = client.GetVersion();
        CardPresenceResult cp = client.GetCard();
        UidResult? ur = (cp.Success && cp.CardPresent) ? client.GetIdCard() : null;
        bool ok = vr.Success || cp.Success;

        if (json)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":").Append(ok ? "true" : "false");
            sb.Append(",\"port\":\"").Append(JsonEscape(client.PortName)).Append("\"");
            sb.Append(",\"baud\":").Append(client.BaudRate);
            sb.Append(",\"version\":\"").Append(JsonEscape(vr.VersionText)).Append("\"");
            sb.Append(",\"versionStatus\":\"").Append(vr.Status).Append("\"");
            sb.Append(",\"cardPresent\":").Append(cp.CardPresent ? "true" : "false");
            sb.Append(",\"cardStatus\":\"").Append(cp.Status).Append("\"");
            if (ur != null && ur.HasUid && ur.Numbers != null)
            {
                sb.Append(",\"uidHex\":\"").Append(ur.Numbers.HexCompact).Append("\"");
                sb.Append(",\"uidDecBE\":").Append(ur.Numbers.DecBigEndian);
                sb.Append(",\"uidDecLE\":").Append(ur.Numbers.DecLittleEndian);
            }
            sb.Append('}');
            Console.WriteLine(sb.ToString());
        }
        else
        {
            Console.WriteLine("Порт: " + client.PortName + " @ " + client.BaudRate + " 8N1");
            Console.WriteLine("GetVersion: " + (vr.Success ? vr.VersionText + " (" + vr.ElapsedMs.ToString("F1") + " мс)" : vr.Status + " — " + vr.ErrorMessage));
            Console.WriteLine("GetCard: " + (cp.Success ? (cp.CardPresent ? "ЕСТЬ КАРТА" : "НЕТ КАРТЫ") + " (" + cp.ElapsedMs.ToString("F1") + " мс)" : cp.Status + " — " + cp.ErrorMessage));
            if (ur != null && ur.HasUid && ur.Numbers != null)
                Console.WriteLine("UID: " + ur.Numbers.HexSpaced + " | DecBE=" + ur.Numbers.DecBigEndian + " | RevDecLE=" + ur.Numbers.DecLittleEndian);
        }
        return ok ? 0 : 1;
    }

    private static int RunPoll(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        int count = GetInt(opts, "count", 10);
        int delay = GetInt(opts, "delay", 200);
        for (int i = 0; i < count; i++)
        {
            CardPresenceResult cp = client.GetCard();
            UidResult? ur = (cp.Success && cp.CardPresent) ? client.GetIdCard() : null;
            if (json)
            {
                Console.WriteLine("{\"i\":" + (i + 1) + ",\"status\":\"" + cp.Status + "\",\"card\":" + (cp.CardPresent ? "true" : "false") +
                                  ",\"uid\":\"" + (ur != null && ur.Numbers != null ? ur.Numbers.HexCompact : "") + "\"}");
            }
            else
            {
                string uidInfo = ur != null && ur.Numbers != null ? " UID=" + ur.Numbers.HexSpaced + " (BE=" + ur.Numbers.DecBigEndian + ", LE=" + ur.Numbers.DecLittleEndian + ")" : "";
                Console.WriteLine("#" + (i + 1) + " [" + cp.ElapsedMs.ToString("F1") + " мс] " + (cp.Success ? (cp.CardPresent ? "КАРТА" : "пусто") : cp.Status.ToString()) + uidInfo);
            }
            if (delay > 0 && i + 1 < count)
                Thread.Sleep(delay);
        }
        return 0;
    }

    private static int RunReadSector(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        int sector = GetInt(opts, "sector", 1);
        string keyStr = opts.ContainsKey("key") && !string.IsNullOrWhiteSpace(opts["key"]) ? opts["key"]! : "FFFFFFFFFFFF";
        byte[] key = Mt625Protocol.ParseHex(keyStr, 6);
        KeyType keyType = GetKeyType(opts);
        SectorIoMode mode = GetMode(opts);

        SectorReadResult res = client.ReadSector(sector, key, keyType, mode);
        if (json)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":").Append(res.Success ? "true" : "false");
            sb.Append(",\"sector\":").Append(sector);
            sb.Append(",\"method\":\"").Append(JsonEscape(res.UsedMethod)).Append("\"");
            sb.Append(",\"fallback\":").Append(res.UsedFallback ? "true" : "false");
            sb.Append(",\"status\":\"").Append(res.Status).Append("\"");
            sb.Append(",\"elapsedMs\":").Append(res.ElapsedMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
            if (res.Success)
            {
                sb.Append(",\"blocks\":[");
                for (int b = 0; b < 3; b++)
                {
                    if (b > 0) sb.Append(',');
                    sb.Append("\"").Append(Mt625Protocol.FormatHex(res.Blocks[b], false)).Append("\"");
                }
                sb.Append(']');
            }
            else
            {
                sb.Append(",\"error\":\"").Append(JsonEscape(res.ErrorMessage)).Append("\"");
            }
            sb.Append('}');
            Console.WriteLine(sb.ToString());
        }
        else
        {
            Console.WriteLine("Сектор " + sector + " | Метод: " + res.UsedMethod + " | Время: " + res.ElapsedMs.ToString("F1") + " мс");
            if (!res.Success)
            {
                Console.Error.WriteLine("ОШИБКА: " + res.Status + " — " + res.ErrorMessage);
                return 1;
            }
            for (int b = 0; b < 3; b++)
                Console.WriteLine("  Блок " + b + ": " + Mt625Protocol.FormatHex(res.Blocks[b]) + "  |" + Mt625Protocol.FormatAscii(res.Blocks[b]) + "|");
        }
        return res.Success ? 0 : 1;
    }

    private static int RunStress(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        StressOptions so = new StressOptions
        {
            Count = GetInt(opts, "count", 100),
            DelayMs = GetInt(opts, "delay", 10),
            AutoReopen = opts.ContainsKey("auto-reopen"),
            Command = ParseStressCmd(opts.ContainsKey("cmd") ? opts["cmd"] : null)
        };
        if (so.Count <= 0) so.Count = 100;

        StressResult sr = client.RunStressTest(so, null, CancellationToken.None);
        if (json)
        {
            Console.WriteLine(
                "{\"ok\":" + (sr.Ok == sr.Completed ? "true" : "false") +
                ",\"completed\":" + sr.Completed +
                ",\"successCount\":" + sr.Ok +
                ",\"successPct\":" + sr.SuccessPercent.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"readTimeouts\":" + sr.ReadTimeouts +
                ",\"writeTimeouts\":" + sr.WriteTimeouts +
                ",\"bccErrors\":" + sr.BccErrors +
                ",\"framingErrors\":" + sr.FramingErrors +
                ",\"reopens\":" + sr.Reopens +
                ",\"minMs\":" + sr.MinMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"avgMs\":" + sr.AvgMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"maxMs\":" + sr.MaxMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"p95Ms\":" + sr.P95Ms.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "}");
        }
        else
        {
            Console.WriteLine("Стресс-тест завершён (" + so.Command + "): " + sr.Completed + " опросов");
            Console.WriteLine("  Успех: " + sr.Ok + " (" + sr.SuccessPercent.ToString("F1") + "%) | Карта обнаружена: " + sr.CardPresentCount);
            Console.WriteLine("  Ошибки: RX timeout=" + sr.ReadTimeouts + ", TX timeout=" + sr.WriteTimeouts + ", BCC=" + sr.BccErrors + ", Framing=" + sr.FramingErrors + ", Port=" + sr.PortErrors + ", Reopen=" + sr.Reopens);
            Console.WriteLine("  RTT (мс): min=" + sr.MinMs.ToString("F1") + " avg=" + sr.AvgMs.ToString("F1") + " max=" + sr.MaxMs.ToString("F1") + " p95=" + sr.P95Ms.ToString("F1"));
        }
        return sr.Ok > 0 ? 0 : 1;
    }

    private static int RunWriteBlock(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        int sector = GetInt(opts, "sector", -1);
        int block = GetInt(opts, "block", -1);
        if (sector < 0 || block < 0 || !opts.ContainsKey("data") || string.IsNullOrWhiteSpace(opts["data"]))
        {
            Console.Error.WriteLine("Укажите --sector <0..15> --block <0..2> --data <32 HEX> --yes");
            return 2;
        }
        byte[] key = Mt625Protocol.ParseHex(opts.ContainsKey("key") && !string.IsNullOrWhiteSpace(opts["key"]) ? opts["key"]! : "FFFFFFFFFFFF", 6);
        byte[] data = Mt625Protocol.ParseHex(opts["data"]!, 16);
        WriteResult wr = client.WriteBlockVerified(sector, block, key, GetKeyType(opts), data);
        PrintWriteResult(wr, json);
        return wr.Success ? 0 : 1;
    }

    private static int RunWriteSector(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        int sector = GetInt(opts, "sector", -1);
        if (sector < 0 || !opts.ContainsKey("b0") || !opts.ContainsKey("b1") || !opts.ContainsKey("b2"))
        {
            Console.Error.WriteLine("Укажите --sector <1..15> --b0 <32 HEX> --b1 <32 HEX> --b2 <32 HEX> --yes");
            return 2;
        }
        byte[] key = Mt625Protocol.ParseHex(opts.ContainsKey("key") && !string.IsNullOrWhiteSpace(opts["key"]) ? opts["key"]! : "FFFFFFFFFFFF", 6);
        byte[] b0 = Mt625Protocol.ParseHex(opts["b0"]!, 16);
        byte[] b1 = Mt625Protocol.ParseHex(opts["b1"]!, 16);
        byte[] b2 = Mt625Protocol.ParseHex(opts["b2"]!, 16);
        WriteResult wr = client.WriteSectorVerified(sector, key, b0, b1, b2, GetMode(opts));
        PrintWriteResult(wr, json);
        return wr.Success ? 0 : 1;
    }

    private static int RunWriteKey(Mt625Client client, Dictionary<string, string?> opts, bool json)
    {
        int sector = GetInt(opts, "sector", -1);
        if (sector < 0 || !opts.ContainsKey("new-key") || string.IsNullOrWhiteSpace(opts["new-key"]))
        {
            Console.Error.WriteLine("Укажите --sector <0..15> --key <текущий 12 HEX> --new-key <новый 12 HEX> --yes");
            return 2;
        }
        byte[] key = Mt625Protocol.ParseHex(opts.ContainsKey("key") && !string.IsNullOrWhiteSpace(opts["key"]) ? opts["key"]! : "FFFFFFFFFFFF", 6);
        byte[] newKey = Mt625Protocol.ParseHex(opts["new-key"]!, 6);
        WriteResult wr = client.WriteKeyVerified(sector, key, GetKeyType(opts), newKey);
        PrintWriteResult(wr, json);
        return wr.Success ? 0 : 1;
    }

    private static void PrintWriteResult(WriteResult wr, bool json)
    {
        if (json)
        {
            Console.WriteLine("{\"ok\":" + (wr.Success ? "true" : "false") +
                              ",\"verified\":" + (wr.Verified ? "true" : "false") +
                              ",\"method\":\"" + JsonEscape(wr.UsedMethod) + "\"" +
                              ",\"status\":\"" + wr.Status + "\"" +
                              ",\"message\":\"" + JsonEscape(wr.Message) + "\"}");
        }
        else
        {
            Console.WriteLine("[" + wr.UsedMethod + "] " + wr.Message + " (" + wr.ElapsedMs.ToString("F1") + " мс)");
        }
    }

    private static int RunSelfTest(bool json)
    {
        List<string> passed = new List<string>();
        List<string> failed = new List<string>();

        void Check(string name, Action act)
        {
            try
            {
                act();
                passed.Add(name);
            }
            catch (Exception ex)
            {
                failed.Add(name + ": " + ex.Message);
            }
        }

        void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        byte[] ff = Mt625Protocol.ParseHex("FFFFFFFFFFFF", 6);
        byte[] newKey = Mt625Protocol.ParseHex("A0A1A2A3A4A5", 6);

        Check("BCC vector GetVersion", () =>
        {
            string hex = Mt625Protocol.FormatHex(Mt625Protocol.BuildFrame(0x31, 0x40));
            Assert(hex == "02 00 02 31 40 03 72", "получено: " + hex);
        });

        Check("BCC vector GetCard", () =>
        {
            string hex = Mt625Protocol.FormatHex(Mt625Protocol.BuildFrame(0x34, 0x30));
            Assert(hex == "02 00 02 34 30 03 07", "получено: " + hex);
        });

        Check("BCC vector GetIdCard", () =>
        {
            string hex = Mt625Protocol.FormatHex(Mt625Protocol.BuildFrame(0x34, 0x31));
            Assert(hex == "02 00 02 34 31 03 06", "получено: " + hex);
        });

        Check("UID Hex/DecBE/RevDecLE", () =>
        {
            UidNumbers n = Mt625Protocol.FormatUidNumbers(new byte[] { 0x03, 0x9E, 0x62, 0x2B });
            Assert(n.HexCompact == "039E622B", "hex=" + n.HexCompact);
            Assert(n.DecBigEndian == 0x039E622BUL, "BE=" + n.DecBigEndian);
            Assert(n.DecLittleEndian == 0x2B629E03UL, "LE=" + n.DecLittleEndian);
        });

        Check("GetVersion + GetCard + GetIdCard", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                VersionResult v = c.GetVersion();
                Assert(v.Success && v.VersionText == "MT625-MOCK v2.1", "FW=" + v.VersionText);
                CardPresenceResult cp = c.GetCard();
                Assert(cp.Success && cp.CardPresent, "card missing");
                UidResult u = c.GetIdCard();
                Assert(u.Success && u.HasUid && u.Numbers != null && u.Numbers.HexCompact == "039E622B", "uid mismatch");
            }
        });

        Check("ReadSector Auto -> ReadNew", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                SectorReadResult sr = c.ReadSector(1, ff, KeyType.KeyA, SectorIoMode.Auto);
                Assert(sr.Success && sr.UsedMethod == "ReadNew" && !sr.UsedFallback, "method=" + sr.UsedMethod);
                Assert(Encoding.ASCII.GetString(sr.Blocks[0]) == "RPS-MOCK-CARD-01", "block0 mismatch");
            }
        });

        Check("ReadSector Legacy NAK -> fallback Read1", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { LegacyFirmware = true, SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                SectorReadResult sr = c.ReadSector(1, ff, KeyType.KeyA, SectorIoMode.Auto);
                Assert(sr.Success && sr.UsedFallback && sr.UsedMethod.Contains("Read1"), "method=" + sr.UsedMethod);
                Assert(Encoding.ASCII.GetString(sr.Blocks[1]) == "SECTOR-01-BLK-01", "block1 mismatch");
            }
        });

        Check("CheckKeyB + Read1", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                SectorReadResult sr = c.ReadSector(1, ff, KeyType.KeyB, SectorIoMode.Auto);
                Assert(sr.Success && sr.UsedMethod == "CheckKeyB+Read1", "method=" + sr.UsedMethod);
            }
        });

        Check("WriteBlockVerified + Sector0/Block0 guard", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                byte[] d = Mt625Protocol.ParseHex("00112233445566778899AABBCCDDEEFF", 16);
                WriteResult guard = c.WriteBlockVerified(0, 0, ff, KeyType.KeyA, d);
                Assert(!guard.Success && guard.UsedMethod == "Guard", "guard failed");
                WriteResult wr = c.WriteBlockVerified(2, 1, ff, KeyType.KeyA, d);
                Assert(wr.Success && wr.Verified, wr.Message);
            }
        });

        Check("WriteSectorVerified (WriteNew + Legacy fallback)", () =>
        {
            byte[] b0 = Mt625Protocol.ParseHex("0102030405060708090A0B0C0D0E0F10", 16);
            byte[] b1 = Mt625Protocol.ParseHex("1112131415161718191A1B1C1D1E1F20", 16);
            byte[] b2 = Mt625Protocol.ParseHex("2122232425262728292A2B2C2D2E2F30", 16);

            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                WriteResult guard = c.WriteSectorVerified(0, ff, b0, b1, b2, SectorIoMode.Auto);
                Assert(!guard.Success && guard.UsedMethod == "Guard", "sector0 guard failed");

                WriteResult wNew = c.WriteSectorVerified(3, ff, b0, b1, b2, SectorIoMode.Auto);
                Assert(wNew.Success && wNew.Verified && wNew.UsedMethod.StartsWith("WriteNew"), "wNew method=" + wNew.UsedMethod + " msg=" + wNew.Message);

                m.LegacyFirmware = true;
                WriteResult wLeg = c.WriteSectorVerified(4, ff, b0, b1, b2, SectorIoMode.Auto);
                Assert(wLeg.Success && wLeg.Verified && wLeg.UsedMethod.StartsWith("Fallback"), "wLeg method=" + wLeg.UsedMethod + " msg=" + wLeg.Message);
            }
        });

        Check("WriteKeyVerified", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                WriteResult wk = c.WriteKeyVerified(5, ff, KeyType.KeyA, newKey);
                Assert(wk.Success && wk.Verified, wk.Message);
                Assert(!c.CheckKey(5, ff, KeyType.KeyA).KeyValid, "old key still valid");
                Assert(c.CheckKey(5, newKey, KeyType.KeyA).KeyValid, "new key invalid");
            }
        });

        Check("BccError detection", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { CorruptBccNext = true, SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                CardPresenceResult cp = c.GetCard();
                Assert(!cp.Success && cp.Status == ExchangeStatus.BccError, "status=" + cp.Status);
            }
        });

        Check("WriteTimeout detection", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulateWriteHangNext = true, SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.AutoReopenEnabled = false;
                c.Open("MOCK", 115200, 200);
                CardPresenceResult cp = c.GetCard();
                Assert(!cp.Success && cp.Status == ExchangeStatus.WriteTimeout, "status=" + cp.Status);
            }
        });

        Check("StressTest + AutoReopen after 3 timeouts", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { SimulateReadTimeoutCount = 3, SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 100);
                StressResult sr = c.RunStressTest(new StressOptions { Command = StressCommand.GetCard, Count = 10, DelayMs = 0, AutoReopen = true }, null, CancellationToken.None);
                Assert(sr.Completed == 10 && sr.ReadTimeouts == 3 && sr.Ok == 7 && sr.Reopens == 1,
                    "completed=" + sr.Completed + " ok=" + sr.Ok + " rt=" + sr.ReadTimeouts + " reopens=" + sr.Reopens);
            }
        });

        Check("GetVersion off-by-one length quirk (MT318-625 V4.031)", () =>
        {
            using (MockMt625Transport m = new MockMt625Transport { QuirkGetVersionOffByOneLength = true, SimulatedLatencyMs = 0 })
            using (Mt625Client c = new Mt625Client(m))
            {
                c.Open("MOCK", 115200, 200);
                VersionResult vr = c.GetVersion();
                Assert(vr.Success && vr.VersionText == "MT318-625 V4.031", "ok=" + vr.Success + " status=" + vr.Status + " text=" + vr.VersionText + " err=" + vr.ErrorMessage);
            }
        });

        if (json)
        {
            Console.WriteLine("{\"ok\":" + (failed.Count == 0 ? "true" : "false") +
                              ",\"passed\":" + passed.Count +
                              ",\"failed\":" + failed.Count + "}");
        }
        else
        {
            foreach (string p in passed)
                Console.WriteLine("[PASS] " + p);
            foreach (string f in failed)
                Console.Error.WriteLine("[FAIL] " + f);
            Console.WriteLine(failed.Count == 0
                ? "ALL PASSED (" + passed.Count + "/" + passed.Count + ")"
                : "FAILED: " + failed.Count + " / " + (passed.Count + failed.Count));
        }
        return failed.Count == 0 ? 0 : 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Mt625Tester — утилита диагностики и тестирования считывателя MT625 (RS-232, .NET 4.6.2)");
        Console.WriteLine("Без аргументов запускается графический интерфейс (WinForms).");
        Console.WriteLine();
        Console.WriteLine("Команды CLI:");
        Console.WriteLine("  --list-ports                          Список COM-портов с описаниями PnP");
        Console.WriteLine("  --scan [--baud 115200]                Поиск MT625 по всем COM-портам");
        Console.WriteLine("  --check --port COMx [--json]          GetVersion + GetCard + GetIdCard");
        Console.WriteLine("  --poll --port COMx [--count 10] [--delay 200]");
        Console.WriteLine("  --read-sector --port COMx --sector 1 [--key FFFFFFFFFFFF] [--key-type A|B] [--mode auto|new|legacy]");
        Console.WriteLine("  --stress --port COMx [--cmd card|version|uid] [--count 100] [--delay 10] [--auto-reopen]");
        Console.WriteLine("  --write-block --port COMx --sector 1 --block 0 --data <32 HEX> --yes");
        Console.WriteLine("  --write-sector --port COMx --sector 1 --b0 <HEX> --b1 <HEX> --b2 <HEX> --yes");
        Console.WriteLine("  --write-key --port COMx --sector 1 --key <HEX> --new-key <HEX> --yes");
        Console.WriteLine("  --self-test                           Автопроверка протокола на встроенном эмуляторе");
        Console.WriteLine("  --gui-screenshot <path.png> [--tab 0..3] [--mock] [--mock-legacy]");
        Console.WriteLine();
        Console.WriteLine("Общие опции:");
        Console.WriteLine("  --baud <115200>  --timeout <300>  --mock  --mock-legacy  --mock-uid <HEX>  --mock-no-card");
        Console.WriteLine("  --auto-reopen    --verbose        --json  --yes");
    }

    private static Dictionary<string, string?> ParseArgs(string[] args)
    {
        Dictionary<string, string?> dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal) && !a.StartsWith("-", StringComparison.Ordinal))
                continue;
            string key = a.TrimStart('-');
            string? val = null;
            int eq = key.IndexOf('=');
            if (eq >= 0)
            {
                val = key.Substring(eq + 1);
                key = key.Substring(0, eq);
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
            {
                val = args[i + 1];
                i++;
            }
            dict[key] = val;
        }
        return dict;
    }

    private static int GetInt(Dictionary<string, string?> opts, string key, int defVal)
    {
        if (opts.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) && int.TryParse(v, out int n))
            return n;
        return defVal;
    }

    private static KeyType GetKeyType(Dictionary<string, string?> opts)
    {
        if (opts.TryGetValue("key-type", out string? v) && v != null && v.Equals("B", StringComparison.OrdinalIgnoreCase))
            return KeyType.KeyB;
        return KeyType.KeyA;
    }

    private static SectorIoMode GetMode(Dictionary<string, string?> opts)
    {
        if (opts.TryGetValue("mode", out string? v) && v != null)
        {
            if (v.Equals("new", StringComparison.OrdinalIgnoreCase)) return SectorIoMode.NewOnly;
            if (v.Equals("legacy", StringComparison.OrdinalIgnoreCase)) return SectorIoMode.LegacyOnly;
        }
        return SectorIoMode.Auto;
    }

    private static StressCommand ParseStressCmd(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return StressCommand.GetCard;
        if (v!.Equals("version", StringComparison.OrdinalIgnoreCase)) return StressCommand.GetVersion;
        if (v.Equals("uid", StringComparison.OrdinalIgnoreCase) || v.Equals("card+uid", StringComparison.OrdinalIgnoreCase))
            return StressCommand.GetCardAndUid;
        return StressCommand.GetCard;
    }

    private static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }
}
