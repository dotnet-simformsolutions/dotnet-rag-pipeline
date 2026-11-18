namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Creates the errors for files that are refused on purpose (too large, active content, appended data…). Their
/// message is written for the user, so a reader's catch-all "this file is damaged" wrapper lets them through unchanged.
/// </summary>
internal static class DocumentRejection
{
    private const string Marker = "RagPoc.DocumentRejection";

    public static InvalidDataException Create(string message)
    {
        var exception = new InvalidDataException(message);
        exception.Data[Marker] = true;
        return exception;
    }

    public static bool Is(Exception exception) => exception is InvalidDataException && exception.Data.Contains(Marker);
}
