namespace TrueNasAdminMcp.TrueNas;

public sealed class TrueNasApiException : Exception
{
    public TrueNasApiException(string method, int code, string message)
        : base($"TrueNAS method '{method}' failed ({code}): {message}")
    {
        Method = method;
        Code = code;
    }

    public string Method { get; }

    public int Code { get; }
}
