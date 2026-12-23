using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Mt625Tester;

public enum LogLevel
{
    Info,
    Tx,
    Rx,
    Warn,
    Error
}

public sealed class CommLogEntry
{
    public DateTime Timestamp { get; set; }
    public LogLevel Level { get; set; }
    public string Text { get; set; } = string.Empty;
}

public enum KeyType
{
    KeyA,
    KeyB
}

public enum SectorIoMode
{
    Auto,
    NewOnly,
    LegacyOnly
}

public enum StressCommand
{
    GetCard,
    GetVersion,
    GetCardAndUid
}

public sealed class SessionStats
{
    public long TxCount { get; set; }
    public long OkCount { get; set; }
    public long NakCount { get; set; }
    public long ReadTimeouts { get; set; }
    public long WriteTimeouts { get; set; }
    public long BccErrors { get; set; }
    public long FramingErrors { get; set; }
    public long PortErrors { get; set; }
    public long ReopenCount { get; set; }
    public int ConsecutiveTimeouts { get; set; }

    public SessionStats Clone() => new SessionStats
    {
        TxCount = TxCount,
        OkCount = OkCount,
        NakCount = NakCount,
        ReadTimeouts = ReadTimeouts,
        WriteTimeouts = WriteTimeouts,
        BccErrors = BccErrors,
        FramingErrors = FramingErrors,
        PortErrors = PortErrors,
        ReopenCount = ReopenCount,
        ConsecutiveTimeouts = ConsecutiveTimeouts
    };

    public void Reset()
    {
        TxCount = 0;
        OkCount = 0;
        NakCount = 0;
        ReadTimeouts = 0;
        WriteTimeouts = 0;
        BccErrors = 0;
        FramingErrors = 0;
        PortErrors = 0;
        ReopenCount = 0;
        ConsecutiveTimeouts = 0;
    }
}

public sealed class VersionResult
{
    public bool Success { get; set; }
    public ExchangeStatus Status { get; set; }
    public byte[] RawBytes { get; set; } = new byte[0];
    public string VersionText { get; set; } = string.Empty;
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class CardPresenceResult
{
    public bool Success { get; set; }
    public bool CardPresent { get; set; }
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class UidResult
{
    public bool Success { get; set; }
    public bool HasUid { get; set; }
    public byte[] UidBytes { get; set; } = new byte[0];
    public UidNumbers? Numbers { get; set; }
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class KeyCheckResult
{
    public bool Success { get; set; }
    public bool KeyValid { get; set; }
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class BlockReadResult
{
    public bool Success { get; set; }
    public bool ReaderAccepted { get; set; }
    public byte[] Data { get; set; } = new byte[0];
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class SectorReadResult
{
    public bool Success { get; set; }
    public int Sector { get; set; }
    public string UsedMethod { get; set; } = string.Empty;
    public byte[][] Blocks { get; set; } = new byte[3][] { new byte[0], new byte[0], new byte[0] };
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
    public bool UsedFallback { get; set; }
}

public sealed class WriteResult
{
    public bool Success { get; set; }
    public bool Verified { get; set; }
    public string UsedMethod { get; set; } = string.Empty;
    public ExchangeStatus Status { get; set; }
    public double ElapsedMs { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class StressOptions
{
    public StressCommand Command { get; set; } = StressCommand.GetCard;
    public int Count { get; set; } = 100; // 0 = бесконечно до отмены
    public int DelayMs { get; set; } = 20;
    public bool AutoReopen { get; set; } = true;
}

public sealed class StressResult
{
    public int Completed { get; set; }
    public int Ok { get; set; }
    public int CardPresentCount { get; set; }
    public int ReadTimeouts { get; set; }
    public int WriteTimeouts { get; set; }
    public int BccErrors { get; set; }
    public int FramingErrors { get; set; }
    public int PortErrors { get; set; }
    public int NakCount { get; set; }
    public int Reopens { get; set; }
    public double MinMs { get; set; }
    public double AvgMs { get; set; }
    public double MaxMs { get; set; }
    public double P95Ms { get; set; }
    public bool Cancelled { get; set; }
    public double SuccessPercent => Completed > 0 ? (Ok * 100.0) / Completed : 0.0;
}

public sealed class Mt625Client : IDisposable
{
    private readonly ISerialTransport _transport;
    private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);
    private readonly SessionStats _stats = new SessionStats();

    public int TimeoutMs { get; set; } = 300;
    public bool AutoReopenEnabled { get; set; } = true;
    public int AutoReopenThreshold { get; set; } = 3;
    public bool LogRawFrames { get; set; } = true;
    public bool IsOpen => _transport.IsOpen;
    public string PortName => _transport.PortName;
    public int BaudRate => _transport.BaudRate;
    public ISerialTransport Transport => _transport;

    public event Action<CommLogEntry>? OnLog;

    public Mt625Client(ISerialTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public SessionStats GetStatsSnapshot()
    {
        lock (_stats)
        {
            return _stats.Clone();
        }
    }

    public void ResetStats()
    {
        lock (_stats)
        {
            _stats.Reset();
        }
    }

    public void Open(string portName, int baudRate, int timeoutMs)
    {
        _ioLock.Wait();
        try
        {
            TimeoutMs = Math.Max(50, timeoutMs);
            _transport.Open(portName, baudRate, TimeoutMs, TimeoutMs);
            lock (_stats)
            {
                _stats.ConsecutiveTimeouts = 0;
            }
            EmitLog(LogLevel.Info, "Порт открыт: " + _transport.PortName + " @ " + _transport.BaudRate + " 8N1, timeout=" + TimeoutMs + " мс");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Close()
    {
        _ioLock.Wait();
        try
        {
            if (_transport.IsOpen)
            {
                string p = _transport.PortName;
                _transport.Close();
                EmitLog(LogLevel.Info, "Порт закрыт: " + p);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Reopen()
    {
        _ioLock.Wait();
        try
        {
            ReopenCore("ручной Reopen");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private void ReopenCore(string reason)
    {
        EmitLog(LogLevel.Warn, "Reopen порта " + _transport.PortName + " (" + reason + ", Close -> 100мс -> Open)...");
        Exception? reopenError = null;
        Thread t = new Thread(() =>
        {
            try
            {
                _transport.Reopen();
            }
            catch (Exception ex)
            {
                reopenError = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Mt625Reopen"
        };
        t.Start();
        if (!t.Join(3000))
            throw new TimeoutException("Reopen превысил 3 с (возможен зависший USB-COM драйвер).");
        if (reopenError != null)
            throw reopenError;

        lock (_stats)
        {
            _stats.ReopenCount++;
            _stats.ConsecutiveTimeouts = 0;
        }
        EmitLog(LogLevel.Info, "Reopen выполнен: " + _transport.PortName);
    }

    private void EmitLog(LogLevel level, string text)
    {
        Action<CommLogEntry>? handler = OnLog;
        if (handler != null)
        {
            handler(new CommLogEntry
            {
                Timestamp = DateTime.Now,
                Level = level,
                Text = text
            });
        }
        if (level == LogLevel.Error || level == LogLevel.Warn)
            AppLogger.Warn("MT625", text);
    }

    public FrameExchangeResult ExchangeFrame(byte cmdGroup, byte opcode, byte[]? payload = null, int? timeoutOverrideMs = null)
    {
        _ioLock.Wait();
        try
        {
            return ExchangeFrameCore(cmdGroup, opcode, payload, timeoutOverrideMs ?? TimeoutMs, true);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private FrameExchangeResult ExchangeFrameCore(byte cmdGroup, byte opcode, byte[]? payload, int timeoutMs, bool allowAutoReopen)
    {
        FrameExchangeResult result = new FrameExchangeResult();
        byte[] tx = Mt625Protocol.BuildFrame(cmdGroup, opcode, payload);
        result.TxBytes = tx;

        if (!_transport.IsOpen)
        {
            result.Status = ExchangeStatus.PortError;
            result.ErrorMessage = "Порт не открыт.";
            lock (_stats) { _stats.PortErrors++; }
            return result;
        }

        string cmdName = Mt625Protocol.DescribeCommand(cmdGroup, opcode);
        Stopwatch sw = Stopwatch.StartNew();

        try
        {
            _transport.Purge();
        }
        catch (Exception ex)
        {
            EmitLog(LogLevel.Warn, "Purge ошибка: " + ex.Message);
        }

        lock (_stats) { _stats.TxCount++; }
        if (LogRawFrames)
            EmitLog(LogLevel.Tx, cmdName + " [" + tx.Length + "B]: " + Mt625Protocol.FormatHex(tx));

        TransportIoResult wr = _transport.Write(tx, 0, tx.Length, timeoutMs);
        if (wr.Status != TransportIoStatus.Ok || wr.BytesTransferred != tx.Length)
        {
            sw.Stop();
            result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            if (wr.Status == TransportIoStatus.Timeout)
            {
                result.Status = ExchangeStatus.WriteTimeout;
                result.ErrorMessage = wr.ErrorMessage;
                EmitLog(LogLevel.Error, cmdName + " WriteTimeout (" + result.ElapsedMs.ToString("F1") + " мс): " + wr.ErrorMessage);
                HandleTimeout(true, allowAutoReopen);
            }
            else
            {
                result.Status = ExchangeStatus.PortError;
                result.ErrorMessage = wr.ErrorMessage;
                lock (_stats) { _stats.PortErrors++; }
                EmitLog(LogLevel.Error, cmdName + " TX PortError: " + wr.ErrorMessage);
            }
            return result;
        }

        // Раздельный бюджет времени: полные timeoutMs на чтение ответа после завершения записи
        Stopwatch readSw = Stopwatch.StartNew();
        int discarded = 0;
        byte[] single = new byte[1];
        bool foundStx = false;

        while (true)
        {
            int remaining = timeoutMs - (int)readSw.ElapsedMilliseconds;
            if (remaining <= 0)
                return FinishReadTimeout(result, sw, cmdName, "таймаут ожидания STX", allowAutoReopen, discarded);

            TransportIoResult rd = _transport.Read(single, 0, 1, remaining);
            if (rd.Status == TransportIoStatus.Timeout)
                return FinishReadTimeout(result, sw, cmdName, rd.ErrorMessage, allowAutoReopen, discarded);
            if (rd.Status == TransportIoStatus.PortError)
                return FinishPortError(result, sw, cmdName, rd.ErrorMessage);

            byte b = single[0];
            if (b == Mt625Protocol.Stx)
            {
                foundStx = true;
                break;
            }
            if (b == Mt625Protocol.Etx)
            {
                int rem2 = Math.Max(30, timeoutMs - (int)readSw.ElapsedMilliseconds);
                TransportIoResult rd2 = _transport.Read(single, 0, 1, rem2);
                if (rd2.Status == TransportIoStatus.Ok && single[0] == Mt625Protocol.Etx)
                {
                    sw.Stop();
                    result.Status = ExchangeStatus.NakUnsupported;
                    result.RxBytes = new byte[] { 0x03, 0x03 };
                    result.DiscardedPrefixBytes = discarded;
                    result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                    result.ErrorMessage = "Команда не поддерживается прошивкой (NAK 03 03)";
                    lock (_stats)
                    {
                        _stats.NakCount++;
                        _stats.ConsecutiveTimeouts = 0;
                    }
                    EmitLog(LogLevel.Warn, cmdName + " NAK [03 03] (" + result.ElapsedMs.ToString("F1") + " мс)");
                    return result;
                }
                discarded += rd2.Status == TransportIoStatus.Ok ? 2 : 1;
                continue;
            }
            discarded++;
            if (discarded > 256)
            {
                sw.Stop();
                result.Status = ExchangeStatus.FramingError;
                result.DiscardedPrefixBytes = discarded;
                result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                result.ErrorMessage = "Слишком много мусорных байт до STX (" + discarded + ").";
                lock (_stats) { _stats.FramingErrors++; }
                EmitLog(LogLevel.Error, cmdName + " FramingError: " + result.ErrorMessage);
                return result;
            }
        }

        if (!foundStx)
            return FinishReadTimeout(result, sw, cmdName, "STX не найден", allowAutoReopen, discarded);

        result.DiscardedPrefixBytes = discarded;
        byte[] lenBuf = new byte[2];
        ExchangeStatus lenStatus = ReadExact(lenBuf, 2, readSw, timeoutMs, out string lenErr);
        if (lenStatus == ExchangeStatus.ReadTimeout)
            return FinishReadTimeout(result, sw, cmdName, "таймаут длины: " + lenErr, allowAutoReopen, discarded);
        if (lenStatus == ExchangeStatus.PortError)
            return FinishPortError(result, sw, cmdName, lenErr);

        int payloadLen = (lenBuf[0] << 8) | lenBuf[1];
        result.PayloadLength = payloadLen;
        if (payloadLen < 2 || payloadLen > 512)
        {
            sw.Stop();
            result.Status = ExchangeStatus.FramingError;
            result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            result.ErrorMessage = "Некорректная длина пакета: " + payloadLen;
            lock (_stats) { _stats.FramingErrors++; }
            EmitLog(LogLevel.Error, cmdName + " FramingError: " + result.ErrorMessage);
            return result;
        }

        byte[] rest = new byte[payloadLen + 2]; // payload + ETX + BCC
        ExchangeStatus restStatus = ReadExact(rest, rest.Length, readSw, timeoutMs, out string restErr);
        if (restStatus == ExchangeStatus.ReadTimeout)
            return FinishReadTimeout(result, sw, cmdName, "таймаут тела: " + restErr, allowAutoReopen, discarded);
        if (restStatus == ExchangeStatus.PortError)
            return FinishPortError(result, sw, cmdName, restErr);

        byte[] full = new byte[3 + rest.Length];
        full[0] = Mt625Protocol.Stx;
        full[1] = lenBuf[0];
        full[2] = lenBuf[1];
        Array.Copy(rest, 0, full, 3, rest.Length);

        // Особенность прошивки MT318-625 V4.031 (GetVersion): Len занижен на 1 байт,
        // поэтому ETX оказывается на последнем прочитанном байте, а BCC идёт следом.
        bool offByOneAdjusted = false;
        if (full[full.Length - 2] != Mt625Protocol.Etx && full[full.Length - 1] == Mt625Protocol.Etx)
        {
            byte[] extraBcc = new byte[1];
            int remExtra = Math.Max(50, timeoutMs - (int)readSw.ElapsedMilliseconds);
            TransportIoResult rdExtra = _transport.Read(extraBcc, 0, 1, remExtra);
            if (rdExtra.Status == TransportIoStatus.Ok && rdExtra.BytesTransferred == 1)
            {
                byte[] extended = new byte[full.Length + 1];
                Array.Copy(full, extended, full.Length);
                extended[extended.Length - 1] = extraBcc[0];
                full = extended;
                offByOneAdjusted = true;
            }
        }

        sw.Stop();
        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        result.RxBytes = full;

        if (LogRawFrames)
        {
            string notes = (discarded > 0 ? " (пропущено " + discarded + "B мусора)" : "") +
                           (offByOneAdjusted ? " (Len off-by-one -> дочитан BCC)" : "");
            EmitLog(LogLevel.Rx, cmdName + " [" + full.Length + "B, " + result.ElapsedMs.ToString("F1") + " мс]" + notes + ": " + Mt625Protocol.FormatHex(full));
        }

        if (full[full.Length - 2] != Mt625Protocol.Etx)
        {
            result.Status = ExchangeStatus.FramingError;
            result.ErrorMessage = "Неверный ETX: 0x" + full[full.Length - 2].ToString("X2");
            lock (_stats) { _stats.FramingErrors++; }
            EmitLog(LogLevel.Error, cmdName + " FramingError: " + result.ErrorMessage);
            return result;
        }

        byte expectedBcc = Mt625Protocol.CalcBcc(full, full.Length - 1);
        byte actualBcc = full[full.Length - 1];
        if (expectedBcc != actualBcc)
        {
            result.Status = ExchangeStatus.BccError;
            result.ErrorMessage = "BCC не совпал: расчёт=0x" + expectedBcc.ToString("X2") + ", получено=0x" + actualBcc.ToString("X2");
            lock (_stats) { _stats.BccErrors++; }
            EmitLog(LogLevel.Error, cmdName + " BccError: " + result.ErrorMessage);
            return result;
        }

        result.Status = ExchangeStatus.Ok;
        lock (_stats)
        {
            _stats.OkCount++;
            _stats.ConsecutiveTimeouts = 0;
        }
        return result;
    }

    private ExchangeStatus ReadExact(byte[] dst, int count, Stopwatch sw, int timeoutMs, out string error)
    {
        int read = 0;
        while (read < count)
        {
            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                error = "получено " + read + "/" + count + " байт";
                return ExchangeStatus.ReadTimeout;
            }
            TransportIoResult rd = _transport.Read(dst, read, count - read, remaining);
            if (rd.Status == TransportIoStatus.Timeout)
            {
                error = rd.ErrorMessage + " (" + read + "/" + count + " байт)";
                return ExchangeStatus.ReadTimeout;
            }
            if (rd.Status == TransportIoStatus.PortError)
            {
                error = rd.ErrorMessage;
                return ExchangeStatus.PortError;
            }
            read += rd.BytesTransferred;
        }
        error = string.Empty;
        return ExchangeStatus.Ok;
    }

    private FrameExchangeResult FinishReadTimeout(FrameExchangeResult result, Stopwatch sw, string cmdName, string msg, bool allowAutoReopen, int discarded)
    {
        sw.Stop();
        result.Status = ExchangeStatus.ReadTimeout;
        result.DiscardedPrefixBytes = discarded;
        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        result.ErrorMessage = msg;
        EmitLog(LogLevel.Error, cmdName + " ReadTimeout (" + result.ElapsedMs.ToString("F1") + " мс): " + msg);
        HandleTimeout(false, allowAutoReopen);
        return result;
    }

    private FrameExchangeResult FinishPortError(FrameExchangeResult result, Stopwatch sw, string cmdName, string msg)
    {
        sw.Stop();
        result.Status = ExchangeStatus.PortError;
        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        result.ErrorMessage = msg;
        lock (_stats) { _stats.PortErrors++; }
        EmitLog(LogLevel.Error, cmdName + " RX PortError: " + msg);
        return result;
    }

    private void HandleTimeout(bool isWrite, bool allowAutoReopen)
    {
        bool shouldReopen = false;
        lock (_stats)
        {
            if (isWrite) _stats.WriteTimeouts++;
            else _stats.ReadTimeouts++;
            _stats.ConsecutiveTimeouts++;
            if (allowAutoReopen && AutoReopenEnabled && _stats.ConsecutiveTimeouts >= AutoReopenThreshold)
                shouldReopen = true;
        }

        if (shouldReopen)
        {
            try
            {
                ReopenCore("авто-восстановление после " + AutoReopenThreshold + " таймаутов");
            }
            catch (Exception ex)
            {
                EmitLog(LogLevel.Error, "Авто-Reopen не удался: " + ex.Message);
            }
        }
    }

    public VersionResult GetVersion(int? timeoutOverrideMs = null)
    {
        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupSystem, Mt625Protocol.OpGetVersion, null, timeoutOverrideMs);
        VersionResult r = new VersionResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 7 && ex.RxBytes[4] == Mt625Protocol.OpGetVersion)
        {
            int dataLen = ex.RxBytes.Length - 7;
            byte[] data = new byte[Math.Max(0, dataLen)];
            if (dataLen > 0)
                Array.Copy(ex.RxBytes, 5, data, 0, dataLen);
            r.RawBytes = data;
            r.VersionText = Mt625Protocol.FormatAscii(data).Trim();
            r.Success = true;
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ GetVersion.";
        }
        return r;
    }

    public CardPresenceResult GetCard(int? timeoutOverrideMs = null)
    {
        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpGetCard, null, timeoutOverrideMs);
        CardPresenceResult r = new CardPresenceResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 8 && ex.RxBytes[4] == Mt625Protocol.OpGetCard)
        {
            r.Success = true;
            r.CardPresent = ex.RxBytes[5] == Mt625Protocol.StatusOk;
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ GetCard.";
        }
        return r;
    }

    public UidResult GetIdCard(int? timeoutOverrideMs = null)
    {
        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpGetIdCard, null, timeoutOverrideMs);
        UidResult r = new UidResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 8 && ex.RxBytes[4] == Mt625Protocol.OpGetIdCard)
        {
            r.Success = true;
            if (ex.RxBytes[5] == Mt625Protocol.StatusOk)
            {
                int uidLen = ex.PayloadLength - 3;
                if (uidLen > 0 && 6 + uidLen <= ex.RxBytes.Length - 2)
                {
                    byte[] uid = new byte[uidLen];
                    Array.Copy(ex.RxBytes, 6, uid, 0, uidLen);
                    r.HasUid = true;
                    r.UidBytes = uid;
                    r.Numbers = Mt625Protocol.FormatUidNumbers(uid);
                }
            }
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ GetIdCard.";
        }
        return r;
    }

    public KeyCheckResult CheckKey(int sector, byte[] key6, KeyType keyType)
    {
        ValidateSector(sector);
        ValidateLength(key6, 6, "ключ");
        byte op = keyType == KeyType.KeyA ? Mt625Protocol.OpCheckKeyA : Mt625Protocol.OpCheckKeyB;
        byte[] payload = new byte[7];
        payload[0] = (byte)sector;
        Array.Copy(key6, 0, payload, 1, 6);

        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, op, payload);
        KeyCheckResult r = new KeyCheckResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 9 && ex.RxBytes[4] == op)
        {
            r.Success = true;
            r.KeyValid = ex.RxBytes[6] == Mt625Protocol.StatusOk;
            if (!r.KeyValid) r.ErrorMessage = "Чужой ключ или нет карты в поле.";
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ CheckKey.";
        }
        return r;
    }

    public BlockReadResult Read1(int sector, int block)
    {
        ValidateSector(sector);
        ValidateBlock(block);
        byte[] payload = new byte[] { (byte)sector, (byte)block };
        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpRead1, payload);
        BlockReadResult r = new BlockReadResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 10 && ex.RxBytes[4] == Mt625Protocol.OpRead1)
        {
            r.Success = true;
            if (ex.RxBytes[7] == Mt625Protocol.StatusOk && ex.RxBytes.Length >= 26)
            {
                byte[] data = new byte[16];
                Array.Copy(ex.RxBytes, 8, data, 0, 16);
                r.ReaderAccepted = true;
                r.Data = data;
            }
            else
            {
                r.ErrorMessage = "Ошибка чтения блока " + block + ".";
            }
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ Read1.";
        }
        return r;
    }

    public WriteResult Write1Raw(int sector, int block, byte[] data16)
    {
        ValidateSector(sector);
        ValidateBlock(block);
        ValidateLength(data16, 16, "данные блока");
        byte[] payload = new byte[18];
        payload[0] = (byte)sector;
        payload[1] = (byte)block;
        Array.Copy(data16, 0, payload, 2, 16);

        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpWrite1, payload);
        WriteResult r = new WriteResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            UsedMethod = "Write1",
            Message = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 10 && ex.RxBytes[4] == Mt625Protocol.OpWrite1)
        {
            r.Success = ex.RxBytes[7] == Mt625Protocol.StatusOk;
            r.Message = r.Success ? "Write1 OK" : "Отказ записи Write1";
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.Message = "Неожиданный ответ Write1.";
        }
        return r;
    }

    public WriteResult WriteKeyRaw(int sector, byte[] newKeyA6)
    {
        ValidateSector(sector);
        ValidateLength(newKeyA6, 6, "новый KeyA");
        byte[] payload = new byte[7];
        payload[0] = (byte)sector;
        Array.Copy(newKeyA6, 0, payload, 1, 6);

        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpWriteKey, payload);
        WriteResult r = new WriteResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            UsedMethod = "WriteKey",
            Message = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 9 && ex.RxBytes[4] == Mt625Protocol.OpWriteKey)
        {
            r.Success = ex.RxBytes[6] == Mt625Protocol.StatusOk;
            r.Message = r.Success ? "WriteKeyOk" : "Отказ смены ключа (чужая карта)";
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.Message = "Неожиданный ответ WriteKey.";
        }
        return r;
    }

    public SectorReadResult ReadNew(int sector, byte[] keyA6)
    {
        ValidateSector(sector);
        ValidateLength(keyA6, 6, "KeyA");
        byte[] payload = new byte[8];
        payload[0] = (byte)sector;
        payload[1] = 0x00;
        Array.Copy(keyA6, 0, payload, 2, 6);

        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpReadNew, payload);
        SectorReadResult r = new SectorReadResult
        {
            Sector = sector,
            UsedMethod = "ReadNew",
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            ErrorMessage = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 8 && ex.RxBytes[4] == Mt625Protocol.OpReadNew)
        {
            if (ex.RxBytes[5] == Mt625Protocol.StatusOk && ex.RxBytes.Length >= 58)
            {
                r.Blocks[0] = new byte[16];
                r.Blocks[1] = new byte[16];
                r.Blocks[2] = new byte[16];
                Array.Copy(ex.RxBytes, 6, r.Blocks[0], 0, 16);
                Array.Copy(ex.RxBytes, 23, r.Blocks[1], 0, 16);
                Array.Copy(ex.RxBytes, 40, r.Blocks[2], 0, 16);
                r.Success = true;
            }
            else
            {
                r.ErrorMessage = "Ошибка чтения ReadNew (неверный ключ или нет карты).";
            }
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.ErrorMessage = "Неожиданный ответ ReadNew.";
        }
        return r;
    }

    public WriteResult WriteNewRaw(int sector, byte[] keyA6, byte[] b0, byte[] b1, byte[] b2)
    {
        ValidateSector(sector);
        ValidateLength(keyA6, 6, "KeyA");
        ValidateLength(b0, 16, "блок 0");
        ValidateLength(b1, 16, "блок 1");
        ValidateLength(b2, 16, "блок 2");

        byte[] payload = new byte[58];
        payload[0] = (byte)sector;
        payload[1] = 0x00;
        Array.Copy(keyA6, 0, payload, 2, 6);
        Array.Copy(b0, 0, payload, 8, 16);
        payload[24] = Mt625Protocol.Separator; // tx[29]
        Array.Copy(b1, 0, payload, 25, 16);
        payload[41] = Mt625Protocol.Separator; // tx[46]
        Array.Copy(b2, 0, payload, 42, 16);

        FrameExchangeResult ex = ExchangeFrame(Mt625Protocol.GroupMifare, Mt625Protocol.OpWriteNew, payload);
        WriteResult r = new WriteResult
        {
            Status = ex.Status,
            ElapsedMs = ex.ElapsedMs,
            UsedMethod = "WriteNew",
            Message = ex.ErrorMessage
        };
        if (ex.Status == ExchangeStatus.Ok && ex.RxBytes.Length >= 8 && ex.RxBytes[4] == Mt625Protocol.OpWriteNew)
        {
            r.Success = ex.RxBytes[5] == Mt625Protocol.StatusOk;
            r.Message = r.Success ? "WriteNew OK" : "Отказ записи WriteNew";
        }
        else if (ex.Status == ExchangeStatus.Ok)
        {
            r.Status = ExchangeStatus.FramingError;
            r.Message = "Неожиданный ответ WriteNew.";
        }
        return r;
    }

    public SectorReadResult ReadSector(int sector, byte[] key6, KeyType keyType, SectorIoMode mode)
    {
        ValidateSector(sector);
        ValidateLength(key6, 6, "ключ");
        double totalMs = 0;
        bool usedFallback = false;

        if (keyType == KeyType.KeyA && (mode == SectorIoMode.Auto || mode == SectorIoMode.NewOnly))
        {
            SectorReadResult rn = ReadNew(sector, key6);
            totalMs += rn.ElapsedMs;
            if (rn.Success || mode == SectorIoMode.NewOnly || rn.Status != ExchangeStatus.NakUnsupported)
            {
                rn.ElapsedMs = totalMs;
                return rn;
            }
            usedFallback = true;
            EmitLog(LogLevel.Warn, "ReadNew не поддерживается прошивкой -> fallback на CheckKeyA + Read1(0..2)");
        }

        KeyCheckResult auth = CheckKey(sector, key6, keyType);
        totalMs += auth.ElapsedMs;
        if (!auth.Success || !auth.KeyValid)
        {
            return new SectorReadResult
            {
                Sector = sector,
                UsedMethod = (keyType == KeyType.KeyA ? "CheckKeyA" : "CheckKeyB") + "+Read1",
                Status = auth.Status,
                ElapsedMs = totalMs,
                ErrorMessage = string.IsNullOrEmpty(auth.ErrorMessage) ? "Ошибка авторизации." : auth.ErrorMessage,
                UsedFallback = usedFallback
            };
        }

        byte[][] blocks = new byte[3][];
        for (int b = 0; b < 3; b++)
        {
            BlockReadResult br = Read1(sector, b);
            totalMs += br.ElapsedMs;
            if (!br.Success || !br.ReaderAccepted)
            {
                return new SectorReadResult
                {
                    Sector = sector,
                    UsedMethod = (keyType == KeyType.KeyA ? "CheckKeyA" : "CheckKeyB") + "+Read1",
                    Status = br.Status,
                    ElapsedMs = totalMs,
                    ErrorMessage = "Ошибка чтения блока " + b + ": " + br.ErrorMessage,
                    UsedFallback = usedFallback
                };
            }
            blocks[b] = br.Data;
        }

        return new SectorReadResult
        {
            Success = true,
            Sector = sector,
            UsedMethod = (usedFallback ? "Fallback " : "") + (keyType == KeyType.KeyA ? "CheckKeyA" : "CheckKeyB") + "+Read1",
            Blocks = blocks,
            Status = ExchangeStatus.Ok,
            ElapsedMs = totalMs,
            UsedFallback = usedFallback
        };
    }

    public WriteResult WriteBlockVerified(int sector, int block, byte[] key6, KeyType keyType, byte[] data16)
    {
        ValidateSector(sector);
        ValidateBlock(block);
        ValidateLength(key6, 6, "ключ");
        ValidateLength(data16, 16, "данные блока");

        if (sector == 0 && block == 0)
        {
            return new WriteResult
            {
                Success = false,
                Status = ExchangeStatus.PortError,
                UsedMethod = "Guard",
                Message = "Заблокировано: запись в Сектор 0 Блок 0 (Manufacturer Block) запрещена."
            };
        }

        double totalMs = 0;
        KeyCheckResult auth = CheckKey(sector, key6, keyType);
        totalMs += auth.ElapsedMs;
        if (!auth.Success || !auth.KeyValid)
            return new WriteResult { Success = false, Status = auth.Status, ElapsedMs = totalMs, UsedMethod = "CheckKey", Message = "Авторизация не прошла: " + auth.ErrorMessage };

        WriteResult wr = Write1Raw(sector, block, data16);
        totalMs += wr.ElapsedMs;
        if (!wr.Success)
        {
            wr.ElapsedMs = totalMs;
            return wr;
        }

        Thread.Sleep(50);

        // Пост-проверка (read-after-write)
        KeyCheckResult auth2 = CheckKey(sector, key6, keyType);
        totalMs += auth2.ElapsedMs;
        BlockReadResult rd = Read1(sector, block);
        totalMs += rd.ElapsedMs;
        if (!rd.Success || !rd.ReaderAccepted)
        {
            return new WriteResult
            {
                Success = false,
                Verified = false,
                Status = rd.Status,
                ElapsedMs = totalMs,
                UsedMethod = "Write1+Verify",
                Message = "Записано, но контрольное чтение не удалось: " + rd.ErrorMessage
            };
        }

        bool match = Mt625Protocol.BytesEqual(data16, rd.Data);
        return new WriteResult
        {
            Success = match,
            Verified = match,
            Status = ExchangeStatus.Ok,
            ElapsedMs = totalMs,
            UsedMethod = "Write1+Read1",
            Message = match
                ? "OK: записано и проверено (read-after-write совпал)."
                : "ОШИБКА ВЕРИФИКАЦИИ: считано " + Mt625Protocol.FormatHex(rd.Data)
        };
    }

    public WriteResult WriteSectorVerified(int sector, byte[] keyA6, byte[] b0, byte[] b1, byte[] b2, SectorIoMode mode)
    {
        ValidateSector(sector);
        ValidateLength(keyA6, 6, "KeyA");
        ValidateLength(b0, 16, "блок 0");
        ValidateLength(b1, 16, "блок 1");
        ValidateLength(b2, 16, "блок 2");

        if (sector == 0)
        {
            return new WriteResult
            {
                Success = false,
                Status = ExchangeStatus.PortError,
                UsedMethod = "Guard",
                Message = "Заблокировано: пакетная запись в Сектор 0 запрещена (содержит Manufacturer Block 0)."
            };
        }

        double totalMs = 0;
        bool usedFallback = false;
        string method;

        if (mode == SectorIoMode.Auto || mode == SectorIoMode.NewOnly)
        {
            WriteResult wn = WriteNewRaw(sector, keyA6, b0, b1, b2);
            totalMs += wn.ElapsedMs;
            if (wn.Success)
            {
                method = "WriteNew";
                goto Verify;
            }
            if (mode == SectorIoMode.NewOnly || wn.Status != ExchangeStatus.NakUnsupported)
            {
                wn.ElapsedMs = totalMs;
                return wn;
            }
            usedFallback = true;
            EmitLog(LogLevel.Warn, "WriteNew не поддерживается прошивкой -> fallback на CheckKeyA + Write1(0..2)");
        }

        KeyCheckResult auth = CheckKey(sector, keyA6, KeyType.KeyA);
        totalMs += auth.ElapsedMs;
        if (!auth.Success || !auth.KeyValid)
            return new WriteResult { Success = false, Status = auth.Status, ElapsedMs = totalMs, UsedMethod = "CheckKeyA+Write1", Message = "Авторизация не прошла: " + auth.ErrorMessage };

        byte[][] payload = new byte[][] { b0, b1, b2 };
        for (int b = 0; b < 3; b++)
        {
            WriteResult wr = Write1Raw(sector, b, payload[b]);
            totalMs += wr.ElapsedMs;
            if (!wr.Success)
            {
                wr.ElapsedMs = totalMs;
                wr.UsedMethod = (usedFallback ? "Fallback " : "") + "CheckKeyA+Write1";
                wr.Message = "Блок " + b + ": " + wr.Message;
                return wr;
            }
        }
        method = (usedFallback ? "Fallback " : "") + "CheckKeyA+Write1";

    Verify:
        Thread.Sleep(50);
        SectorReadResult check = ReadSector(sector, keyA6, KeyType.KeyA, mode);
        totalMs += check.ElapsedMs;
        if (!check.Success)
        {
            return new WriteResult
            {
                Success = false,
                Verified = false,
                Status = check.Status,
                ElapsedMs = totalMs,
                UsedMethod = method + "+Verify",
                Message = "Записано, но контрольное чтение не удалось: " + check.ErrorMessage
            };
        }

        bool ok0 = Mt625Protocol.BytesEqual(b0, check.Blocks[0]);
        bool ok1 = Mt625Protocol.BytesEqual(b1, check.Blocks[1]);
        bool ok2 = Mt625Protocol.BytesEqual(b2, check.Blocks[2]);
        bool allOk = ok0 && ok1 && ok2;
        return new WriteResult
        {
            Success = allOk,
            Verified = allOk,
            Status = ExchangeStatus.Ok,
            ElapsedMs = totalMs,
            UsedMethod = method + "+" + check.UsedMethod,
            Message = allOk
                ? "OK: все 3 блока (48 байт) записаны и проверены."
                : "ОШИБКА ВЕРИФИКАЦИИ блоков: b0=" + ok0 + ", b1=" + ok1 + ", b2=" + ok2
        };
    }

    public WriteResult WriteKeyVerified(int sector, byte[] currentKey6, KeyType currentKeyType, byte[] newKeyA6)
    {
        ValidateSector(sector);
        ValidateLength(currentKey6, 6, "текущий ключ");
        ValidateLength(newKeyA6, 6, "новый KeyA");

        double totalMs = 0;
        KeyCheckResult auth = CheckKey(sector, currentKey6, currentKeyType);
        totalMs += auth.ElapsedMs;
        if (!auth.Success || !auth.KeyValid)
            return new WriteResult { Success = false, Status = auth.Status, ElapsedMs = totalMs, UsedMethod = "CheckKey", Message = "Текущий ключ не подошёл: " + auth.ErrorMessage };

        Thread.Sleep(50);

        WriteResult wr = WriteKeyRaw(sector, newKeyA6);
        totalMs += wr.ElapsedMs;
        if (!wr.Success)
        {
            wr.ElapsedMs = totalMs;
            return wr;
        }

        Thread.Sleep(80);

        KeyCheckResult verify = CheckKey(sector, newKeyA6, KeyType.KeyA);
        totalMs += verify.ElapsedMs;
        bool ok = verify.Success && verify.KeyValid;
        return new WriteResult
        {
            Success = ok,
            Verified = ok,
            Status = verify.Status,
            ElapsedMs = totalMs,
            UsedMethod = "WriteKey+CheckKeyA",
            Message = ok
                ? "OK: новый KeyA записан и проверен авторизацией."
                : "ВНИМАНИЕ: WriteKey вернул OK, но новый ключ не проходит CheckKeyA (" + verify.ErrorMessage + ")."
        };
    }

    public StressResult RunStressTest(StressOptions options, Action<StressResult>? progress, CancellationToken ct)
    {
        StressResult sr = new StressResult();
        List<double> latencies = new List<double>(options.Count > 0 ? options.Count : 256);

        bool prevAutoReopen = AutoReopenEnabled;
        long startReopens = GetStatsSnapshot().ReopenCount;
        AutoReopenEnabled = options.AutoReopen;

        try
        {
            int i = 0;
            while (options.Count == 0 || i < options.Count)
            {
                if (ct.IsCancellationRequested)
                {
                    sr.Cancelled = true;
                    break;
                }

                double elapsed = 0;
                ExchangeStatus st = ExchangeStatus.Ok;
                bool cardSeen = false;

                switch (options.Command)
                {
                    case StressCommand.GetCard:
                        CardPresenceResult cp = GetCard();
                        st = cp.Status;
                        elapsed = cp.ElapsedMs;
                        cardSeen = cp.Success && cp.CardPresent;
                        break;
                    case StressCommand.GetVersion:
                        VersionResult vr = GetVersion();
                        st = vr.Status;
                        elapsed = vr.ElapsedMs;
                        break;
                    case StressCommand.GetCardAndUid:
                        CardPresenceResult c2 = GetCard();
                        st = c2.Status;
                        elapsed = c2.ElapsedMs;
                        if (c2.Success && c2.CardPresent)
                        {
                            cardSeen = true;
                            UidResult ur = GetIdCard();
                            elapsed += ur.ElapsedMs;
                            if (ur.Status != ExchangeStatus.Ok)
                                st = ur.Status;
                        }
                        break;
                }

                sr.Completed++;
                if (cardSeen) sr.CardPresentCount++;
                latencies.Add(elapsed);

                switch (st)
                {
                    case ExchangeStatus.Ok: sr.Ok++; break;
                    case ExchangeStatus.NakUnsupported: sr.NakCount++; break;
                    case ExchangeStatus.ReadTimeout: sr.ReadTimeouts++; break;
                    case ExchangeStatus.WriteTimeout: sr.WriteTimeouts++; break;
                    case ExchangeStatus.BccError: sr.BccErrors++; break;
                    case ExchangeStatus.FramingError: sr.FramingErrors++; break;
                    case ExchangeStatus.PortError: sr.PortErrors++; break;
                }

                sr.Reopens = (int)(GetStatsSnapshot().ReopenCount - startReopens);
                UpdateLatencyStats(sr, latencies);

                if (progress != null && (sr.Completed <= 10 || sr.Completed % 5 == 0 || (options.Count > 0 && sr.Completed == options.Count)))
                    progress(sr);

                i++;
                if (options.DelayMs > 0 && (options.Count == 0 || i < options.Count))
                {
                    if (ct.WaitHandle.WaitOne(options.DelayMs))
                    {
                        sr.Cancelled = true;
                        break;
                    }
                }
            }
        }
        finally
        {
            AutoReopenEnabled = prevAutoReopen;
            sr.Reopens = (int)(GetStatsSnapshot().ReopenCount - startReopens);
            UpdateLatencyStats(sr, latencies);
        }

        return sr;
    }

    private static void UpdateLatencyStats(StressResult sr, List<double> latencies)
    {
        if (latencies.Count == 0)
            return;
        double sum = 0;
        double min = latencies[0];
        double max = latencies[0];
        for (int i = 0; i < latencies.Count; i++)
        {
            double v = latencies[i];
            sum += v;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        double[] sorted = latencies.ToArray();
        Array.Sort(sorted);
        int p95Idx = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1);
        sr.MinMs = min;
        sr.AvgMs = sum / latencies.Count;
        sr.MaxMs = max;
        sr.P95Ms = sorted[Math.Max(0, p95Idx)];
    }

    private static void ValidateSector(int sector)
    {
        if (sector < 0 || sector > 15)
            throw new ArgumentOutOfRangeException(nameof(sector), "Номер сектора должен быть от 0 до 15.");
    }

    private static void ValidateBlock(int block)
    {
        if (block < 0 || block > 2)
            throw new ArgumentOutOfRangeException(nameof(block), "Номер блока данных должен быть 0, 1 или 2 (блок 3 — трейлер).");
    }

    private static void ValidateLength(byte[] arr, int expected, string name)
    {
        if (arr == null || arr.Length != expected)
            throw new ArgumentException("Поле «" + name + "» должно содержать ровно " + expected + " байт.");
    }

    public void Dispose()
    {
        Close();
        _ioLock.Dispose();
    }
}
