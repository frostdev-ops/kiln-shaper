using System.Globalization;

namespace KilnShaper.Core.Texts;

/// <summary>Exceptions whose words a player may read: the exception carries a <see cref="TextRef"/> (in its
/// <see cref="Exception.Data"/>) the mod turns into the player's language (<c>KilnShaper.Operations.OperationText.Error(language,
/// exception)</c>), while <see cref="Exception.Message"/> stays English for logs and for callers that show the message as it is.
/// Write it as <c>throw TextErrors.InvalidData(TextRef.Of("errors.example", n), "English {0}")</c>: the English is en.json's
/// text of that key, word for word (a guard test compares them), with positional placeholders only.</summary>
public static class TextErrors
{
    /// <summary>The <see cref="Exception.Data"/> key of the text.</summary>
    public const string DataKey = "KilnShaper.Text";

    /// <summary>A bad file or stream.</summary>
    public static InvalidDataException InvalidData(TextRef text, string english, Exception? inner = null) =>
        With(new InvalidDataException(Message(text, english), inner), text);

    /// <summary>A bad argument.</summary>
    public static ArgumentException Argument(TextRef text, string english) => With(new ArgumentException(Message(text, english)), text);

    /// <summary>A file system refusal.</summary>
    public static IOException IO(TextRef text, string english) => With(new IOException(Message(text, english)), text);

    /// <summary>The text an exception carries for players, or null.</summary>
    public static TextRef? TextOf(Exception e) => e.Data[DataKey] is TextRef text ? text : null;

    private static T With<T>(T e, TextRef text) where T : Exception
    {
        e.Data[DataKey] = text;
        return e;
    }

    private static string Message(TextRef text, string english) =>
        text.Args is { Length: > 0 } args ? string.Format(CultureInfo.InvariantCulture, english, args) : english;
}
