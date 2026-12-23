using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Mt625Tester;

/// <summary>
/// Полноценный эмулятор считывателя MT625 для автономного тестирования (--mock и --self-test).
/// Хранит виртуальную карту Mifare Classic 1K (16 секторов x 3 блока по 16 байт + KeyA/KeyB).
/// </summary>
public sealed class MockMt625Transport : ISerialTransport
{
    private readonly byte[][] _keyA = new byte[16][];
    private readonly byte[][] _keyB = new byte[16][];
    private readonly byte[][][] _blocks = new byte[16][][];
    private readonly Queue<byte> _rxQueue = new Queue<byte>();
    private readonly Random _rng = new Random(42);
    private readonly object _lock = new object();

    private bool _isOpen;
    private int _authedSector = -1;
    private byte[] _uid = new byte[] { 0x03, 0x9E, 0x62, 0x2B };

    public string PortName { get; private set; } = "MOCK";
    public int BaudRate { get; private set; } = 115200;
    public bool IsOpen => _isOpen;

    public bool CardPresent { get; set; } = true;
    public bool LegacyFirmware { get; set; }
    public bool QuirkGetVersionOffByOneLength { get; set; }
    public string FirmwareVersion { get; set; } = "MT625-MOCK v2.1";
    public int DropRatePercent { get; set; }
    public bool CorruptBccNext { get; set; }
    public bool SimulateWriteHangNext { get; set; }
    public int SimulateReadTimeoutCount { get; set; }
    public int SimulatedLatencyMs { get; set; } = 2;

    public MockMt625Transport()
    {
        ResetCard();
    }

    public void SetUid(byte[] uid)
    {
        if (uid == null || (uid.Length != 4 && uid.Length != 7))
            throw new ArgumentException("UID должен быть 4 или 7 байт.", nameof(uid));
        _uid = (byte[])uid.Clone();
    }

    public void ResetCard()
    {
        for (int s = 0; s < 16; s++)
        {
            _keyA[s] = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
            _keyB[s] = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
            _blocks[s] = new byte[3][];
            for (int b = 0; b < 3; b++)
                _blocks[s][b] = new byte[16];
        }

        // Сектор 0 Блок 0 — Manufacturer Block
        Array.Copy(_uid, 0, _blocks[0][0], 0, Math.Min(_uid.Length, 4));
        _blocks[0][0][4] = (byte)(_blocks[0][0][0] ^ _blocks[0][0][1] ^ _blocks[0][0][2] ^ _blocks[0][0][3]);
        _blocks[0][0][5] = 0x08; // SAK Mifare 1K
        _blocks[0][0][6] = 0x04;

        // Сектор 1 — предзаполненные тестовые данные
        byte[] b0 = Encoding.ASCII.GetBytes("RPS-MOCK-CARD-01");
        byte[] b1 = Encoding.ASCII.GetBytes("SECTOR-01-BLK-01");
        byte[] b2 = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01, 0x02, 0x03, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80 };
        Array.Copy(b0, _blocks[1][0], Math.Min(b0.Length, 16));
        Array.Copy(b1, _blocks[1][1], Math.Min(b1.Length, 16));
        Array.Copy(b2, _blocks[1][2], 16);

        _authedSector = -1;
    }

    public void Open(string portName, int baudRate, int readTimeoutMs, int writeTimeoutMs)
    {
        lock (_lock)
        {
            PortName = string.IsNullOrWhiteSpace(portName) ? "MOCK" : portName;
            BaudRate = baudRate;
            _rxQueue.Clear();
            _authedSector = -1;
            _isOpen = true;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            _isOpen = false;
            _rxQueue.Clear();
            _authedSector = -1;
        }
    }

    public void Reopen()
    {
        Close();
        Thread.Sleep(20);
        Open(PortName, BaudRate, 300, 300);
    }

    public void Purge()
    {
        lock (_lock)
        {
            _rxQueue.Clear();
        }
    }

    public TransportIoResult Write(byte[] data, int offset, int count, int timeoutMs)
    {
        lock (_lock)
        {
            if (!_isOpen)
                return TransportIoResult.Error(0, "Mock-порт закрыт.");

            if (SimulateWriteHangNext)
            {
                SimulateWriteHangNext = false;
                return TransportIoResult.Timeout(0, "Mock: имитация зависания TX (CancelIoEx)");
            }

            if (SimulatedLatencyMs > 0)
                Thread.Sleep(SimulatedLatencyMs);

            if (SimulateReadTimeoutCount > 0)
            {
                SimulateReadTimeoutCount--;
                return TransportIoResult.Ok(count);
            }

            if (DropRatePercent > 0 && _rng.Next(100) < DropRatePercent)
                return TransportIoResult.Ok(count);

            byte[] frame = new byte[count];
            Array.Copy(data, offset, frame, 0, count);
            ProcessFrame(frame);
            return TransportIoResult.Ok(count);
        }
    }

    public TransportIoResult Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        lock (_lock)
        {
            if (!_isOpen)
                return TransportIoResult.Error(0, "Mock-порт закрыт.");

            if (_rxQueue.Count == 0)
                return TransportIoResult.Timeout(0, "Mock: таймаут ожидания ответа");

            int toRead = Math.Min(count, _rxQueue.Count);
            for (int i = 0; i < toRead; i++)
                buffer[offset + i] = _rxQueue.Dequeue();

            return TransportIoResult.Ok(toRead);
        }
    }

    private void ProcessFrame(byte[] tx)
    {
        if (tx.Length < 7 || tx[0] != 0x02 || tx[tx.Length - 2] != 0x03)
            return;

        int length = (tx[1] << 8) | tx[2];
        if (tx.Length != length + 5)
            return;

        if (Mt625Protocol.CalcBcc(tx, tx.Length - 1) != tx[tx.Length - 1])
            return;

        byte group = tx[3];
        byte op = tx[4];
        byte[] resp;

        if (group == 0x31 && op == 0x40) // GetVersion
        {
            if (QuirkGetVersionOffByOneLength)
            {
                // Реальный кадр MT318-625 V4.031: Length = 0x0011 (17), фактически 18 байт между Len и ETX.
                byte[] ver = Encoding.ASCII.GetBytes("MT318-625 V4.031");
                byte[] raw = new byte[3 + 2 + ver.Length + 2];
                raw[0] = 0x02;
                raw[1] = 0x00;
                raw[2] = 0x11;
                raw[3] = 0x31;
                raw[4] = 0x40;
                Array.Copy(ver, 0, raw, 5, ver.Length);
                raw[raw.Length - 2] = 0x03;
                raw[raw.Length - 1] = Mt625Protocol.CalcBcc(raw, raw.Length - 1);
                resp = raw;
            }
            else
            {
                byte[] ver = Encoding.ASCII.GetBytes(FirmwareVersion);
                resp = Mt625Protocol.BuildFrame(0x31, 0x40, ver);
            }
        }
        else if (group == 0x34 && op == 0x30) // GetCard
        {
            resp = Mt625Protocol.BuildFrame(0x34, 0x30, new byte[] { CardPresent ? (byte)0x59 : (byte)0x4E });
        }
        else if (group == 0x34 && op == 0x31) // GetIdCard
        {
            if (CardPresent)
            {
                byte[] payload = new byte[1 + _uid.Length];
                payload[0] = 0x59;
                Array.Copy(_uid, 0, payload, 1, _uid.Length);
                resp = Mt625Protocol.BuildFrame(0x34, 0x31, payload);
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x31, new byte[] { 0x4E });
            }
        }
        else if (group == 0x34 && op == 0x32 && length == 9) // CheckKeyA
        {
            int sector = tx[5];
            bool ok = CardPresent && sector < 16 && BytesEqual(tx, 6, _keyA[sector], 0, 6);
            if (ok) _authedSector = sector;
            resp = Mt625Protocol.BuildFrame(0x34, 0x32, new byte[] { (byte)sector, ok ? (byte)0x59 : (byte)0x4E });
        }
        else if (group == 0x34 && op == 0x39 && length == 9) // CheckKeyB
        {
            int sector = tx[5];
            bool ok = CardPresent && sector < 16 && BytesEqual(tx, 6, _keyB[sector], 0, 6);
            if (ok) _authedSector = sector;
            resp = Mt625Protocol.BuildFrame(0x34, 0x39, new byte[] { (byte)sector, ok ? (byte)0x59 : (byte)0x4E });
        }
        else if (group == 0x34 && op == 0x33 && length == 4) // Read1
        {
            int sector = tx[5];
            int block = tx[6];
            if (CardPresent && sector < 16 && block < 3 && _authedSector == sector)
            {
                byte[] payload = new byte[3 + 16];
                payload[0] = (byte)sector;
                payload[1] = (byte)block;
                payload[2] = 0x59;
                Array.Copy(_blocks[sector][block], 0, payload, 3, 16);
                resp = Mt625Protocol.BuildFrame(0x34, 0x33, payload);
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x33, new byte[] { (byte)sector, (byte)block, 0x4E });
            }
        }
        else if (group == 0x34 && op == 0x34 && length == 20) // Write1
        {
            int sector = tx[5];
            int block = tx[6];
            if (CardPresent && sector < 16 && block < 3 && _authedSector == sector)
            {
                Array.Copy(tx, 7, _blocks[sector][block], 0, 16);
                resp = Mt625Protocol.BuildFrame(0x34, 0x34, new byte[] { (byte)sector, (byte)block, 0x59 });
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x34, new byte[] { (byte)sector, (byte)block, 0x4E });
            }
        }
        else if (group == 0x34 && op == 0x35 && length == 9) // WriteKey
        {
            int sector = tx[5];
            if (CardPresent && sector < 16 && _authedSector == sector)
            {
                Array.Copy(tx, 6, _keyA[sector], 0, 6);
                resp = Mt625Protocol.BuildFrame(0x34, 0x35, new byte[] { (byte)sector, 0x59 });
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x35, new byte[] { (byte)sector, 0x4E });
            }
        }
        else if (group == 0x34 && op == 0x3A && length == 10) // ReadNew
        {
            if (LegacyFirmware)
            {
                Enqueue(new byte[] { 0x03, 0x03 });
                return;
            }
            int sector = tx[5];
            bool ok = CardPresent && sector < 16 && BytesEqual(tx, 7, _keyA[sector], 0, 6);
            if (ok)
            {
                byte[] payload = new byte[1 + 16 + 1 + 16 + 1 + 16];
                payload[0] = 0x59;
                Array.Copy(_blocks[sector][0], 0, payload, 1, 16);
                payload[17] = 0x3B;
                Array.Copy(_blocks[sector][1], 0, payload, 18, 16);
                payload[34] = 0x3B;
                Array.Copy(_blocks[sector][2], 0, payload, 35, 16);
                resp = Mt625Protocol.BuildFrame(0x34, 0x3A, payload);
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x3A, new byte[] { 0x4E });
            }
        }
        else if (group == 0x34 && op == 0x3B && length == 60) // WriteNew
        {
            if (LegacyFirmware)
            {
                Enqueue(new byte[] { 0x03, 0x03 });
                return;
            }
            int sector = tx[5];
            bool sepOk = tx[29] == 0x3B && tx[46] == 0x3B;
            bool ok = CardPresent && sector < 16 && sepOk && BytesEqual(tx, 7, _keyA[sector], 0, 6);
            if (ok)
            {
                Array.Copy(tx, 13, _blocks[sector][0], 0, 16);
                Array.Copy(tx, 30, _blocks[sector][1], 0, 16);
                Array.Copy(tx, 47, _blocks[sector][2], 0, 16);
                resp = Mt625Protocol.BuildFrame(0x34, 0x3B, new byte[] { 0x59 });
            }
            else
            {
                resp = Mt625Protocol.BuildFrame(0x34, 0x3B, new byte[] { 0x4E });
            }
        }
        else
        {
            Enqueue(new byte[] { 0x03, 0x03 });
            return;
        }

        if (CorruptBccNext)
        {
            CorruptBccNext = false;
            resp[resp.Length - 1] ^= 0xFF;
        }

        Enqueue(resp);
    }

    private void Enqueue(byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
            _rxQueue.Enqueue(bytes[i]);
    }

    private static bool BytesEqual(byte[] a, int aOff, byte[] b, int bOff, int len)
    {
        for (int i = 0; i < len; i++)
        {
            if (a[aOff + i] != b[bOff + i])
                return false;
        }
        return true;
    }

    public void Dispose()
    {
        Close();
    }
}
