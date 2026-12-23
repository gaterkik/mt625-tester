using System;

namespace Mt625Tester;

public enum TransportIoStatus
{
    Ok,
    Timeout,
    PortError
}

public sealed class TransportIoResult
{
    public TransportIoStatus Status { get; }
    public int BytesTransferred { get; }
    public int ErrorCode { get; }
    public string ErrorMessage { get; }

    public TransportIoResult(TransportIoStatus status, int bytesTransferred, int errorCode = 0, string errorMessage = "")
    {
        Status = status;
        BytesTransferred = bytesTransferred;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    public static TransportIoResult Ok(int bytes) => new TransportIoResult(TransportIoStatus.Ok, bytes);

    public static TransportIoResult Timeout(int bytes = 0, string message = "Таймаут операции") =>
        new TransportIoResult(TransportIoStatus.Timeout, bytes, 0, message);

    public static TransportIoResult Error(int errorCode, string message) =>
        new TransportIoResult(TransportIoStatus.PortError, 0, errorCode, message);
}

public interface ISerialTransport : IDisposable
{
    string PortName { get; }
    int BaudRate { get; }
    bool IsOpen { get; }
    void Open(string portName, int baudRate, int readTimeoutMs, int writeTimeoutMs);
    void Close();
    void Reopen();
    void Purge();
    TransportIoResult Write(byte[] data, int offset, int count, int timeoutMs);
    TransportIoResult Read(byte[] buffer, int offset, int count, int timeoutMs);
}
