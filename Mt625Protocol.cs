using System;
using System.Collections.Generic;
using System.Text;

namespace Mt625Tester;

public enum ExchangeStatus
{
    Ok,
    NakUnsupported,
    ReadTimeout,
    WriteTimeout,
    BccError,
    FramingError,
    PortError
}

public sealed class FrameExchangeResult
{
    public ExchangeStatus Status { get; set; }
    public byte[] TxBytes { get; set; } = new byte[0];
    public byte[] RxBytes { get; set; } = new byte[0];
    public int DiscardedPrefixBytes { get; set; }
    public int PayloadLength { get; set; }
    public double ElapsedMs { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class UidNumbers
{
    public string HexSpaced { get; set; } = string.Empty;
    public string HexCompact { get; set; } = string.Empty;
    public ulong DecBigEndian { get; set; }
    public ulong DecLittleEndian { get; set; }
}

public static class Mt625Protocol
{
    public const byte Stx = 0x02;
    public const byte Etx = 0x03;
    public const byte StatusOk = 0x59; // 'Y'
    public const byte Separator = 0x3B; // ';'

    public const byte GroupSystem = 0x31; // '1'
    public const byte GroupMifare = 0x34; // '4'

    public const byte OpGetVersion = 0x40; // '@'
    public const byte OpGetCard = 0x30;    // '0'
    public const byte OpGetIdCard = 0x31;  // '1'
    public const byte OpCheckKeyA = 0x32;  // '2'
    public const byte OpRead1 = 0x33;      // '3'
    public const byte OpWrite1 = 0x34;     // '4'
    public const byte OpWriteKey = 0x35;   // '5'
    public const byte OpCheckKeyB = 0x39;  // '9'
    public const byte OpReadNew = 0x3A;    // ':'
    public const byte OpWriteNew = 0x3B;   // ';'

    public static byte CalcBcc(byte[] data, int count)
    {
        byte bcc = 0;
        for (int i = 0; i < count; i++)
            bcc ^= data[i];
        return bcc;
    }

    public static byte[] BuildFrame(byte cmdGroup, byte opcode, byte[]? payload = null)
    {
        int payloadLen = payload == null ? 0 : payload.Length;
        int len = 2 + payloadLen;
        byte[] frame = new byte[len + 5];
        frame[0] = Stx;
        frame[1] = (byte)((len >> 8) & 0xFF);
        frame[2] = (byte)(len & 0xFF);
        frame[3] = cmdGroup;
        frame[4] = opcode;
        if (payload != null && payloadLen > 0)
            Array.Copy(payload, 0, frame, 5, payloadLen);
        frame[frame.Length - 2] = Etx;
        frame[frame.Length - 1] = CalcBcc(frame, frame.Length - 1);
        return frame;
    }

    public static byte[] ParseHex(string text, int expectedBytes)
    {
        if (text == null)
            throw new ArgumentException("Пустая HEX-строка.");

        StringBuilder sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ' ' || c == '-' || c == ':' || c == '\t' || c == '\r' || c == '\n')
                continue;
            sb.Append(c);
        }

        string clean = sb.ToString();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(2);

        if (clean.Length % 2 != 0)
            throw new FormatException("Нечётная длина HEX-строки (" + clean.Length + " символов).");

        int byteCount = clean.Length / 2;
        if (expectedBytes > 0 && byteCount != expectedBytes)
            throw new FormatException("Ожидалось " + expectedBytes + " байт (" + (expectedBytes * 2) + " HEX-символов), получено " + byteCount + ".");

        byte[] result = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            int hi = HexDigit(clean[i * 2]);
            int lo = HexDigit(clean[i * 2 + 1]);
            if (hi < 0 || lo < 0)
                throw new FormatException("Недопустимый HEX-символ в позиции " + (i * 2) + ".");
            result[i] = (byte)((hi << 4) | lo);
        }
        return result;
    }

    private static int HexDigit(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    public static string FormatHex(byte[]? data, bool spaces = true)
    {
        if (data == null || data.Length == 0)
            return string.Empty;

        StringBuilder sb = new StringBuilder(data.Length * (spaces ? 3 : 2));
        for (int i = 0; i < data.Length; i++)
        {
            if (spaces && i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2"));
        }
        return sb.ToString();
    }

    public static string FormatHexRange(byte[] data, int offset, int length, bool spaces = true)
    {
        byte[] slice = new byte[length];
        Array.Copy(data, offset, slice, 0, length);
        return FormatHex(slice, spaces);
    }

    public static string FormatAscii(byte[]? data)
    {
        if (data == null || data.Length == 0)
            return string.Empty;

        StringBuilder sb = new StringBuilder(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            sb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
        }
        return sb.ToString();
    }

    public static UidNumbers FormatUidNumbers(byte[] uid)
    {
        ulong be = 0;
        ulong le = 0;
        for (int i = 0; i < uid.Length; i++)
        {
            be = (be << 8) | uid[i];
            le |= ((ulong)uid[i]) << (8 * i);
        }

        return new UidNumbers
        {
            HexSpaced = FormatHex(uid, true),
            HexCompact = FormatHex(uid, false),
            DecBigEndian = be,
            DecLittleEndian = le
        };
    }

    public static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    public static string DescribeCommand(byte group, byte op)
    {
        if (group == GroupSystem && op == OpGetVersion) return "GetVersion";
        if (group == GroupMifare)
        {
            switch (op)
            {
                case OpGetCard: return "GetCard";
                case OpGetIdCard: return "GetIdCard";
                case OpCheckKeyA: return "CheckKeyA";
                case OpCheckKeyB: return "CheckKeyB";
                case OpRead1: return "Read1";
                case OpWrite1: return "Write1";
                case OpWriteKey: return "WriteKey";
                case OpReadNew: return "ReadNew";
                case OpWriteNew: return "WriteNew";
            }
        }
        return "0x" + group.ToString("X2") + ":0x" + op.ToString("X2");
    }
}
