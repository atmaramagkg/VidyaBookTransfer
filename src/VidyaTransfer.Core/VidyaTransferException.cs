namespace VidyaTransfer.Core;

/// <summary>A user-facing transfer error (the Python tool's <c>SystemExit</c> messages).</summary>
public sealed class VidyaTransferException : Exception
{
    public VidyaTransferException(string message) : base(message)
    {
    }
}

public sealed record BookInfo(long Id, string Title, string UrlPath, long Entries);

public sealed record TransferStats(int Containers, int Records);

public sealed record TransferResult(
    string Message,
    IReadOnlyList<string> Log,
    IReadOnlyList<string> Problems,
    TransferStats Stats);

public sealed record TransferProgress(int Percent, string Message);
