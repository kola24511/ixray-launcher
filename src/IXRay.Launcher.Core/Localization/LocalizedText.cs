using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace IXRay.Launcher.Core.Localization;

public sealed record LocalizedText(string Russian, string English) : IFormattable
{
    private const string ExceptionTextKey = "IXRay.Launcher.LocalizedMessage";
    private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly Regex AccessDeniedPath = new(
        "^" + Regex.Escape(TextResources.Values["NativePathAccessDenied"].Russian)
            .Replace(Regex.Escape("{0}"), """(?<path>'[^'\r\n]*'|"[^"\r\n]*")""", StringComparison.Ordinal)
            .Replace(Regex.Escape("{1}"), "(?<punctuation>[.!]?)", StringComparison.Ordinal) + "$",
        RegexOptions.CultureInvariant);

    public bool HasText => Russian.Length > 0 || English.Length > 0;

    public string For(bool english) => english ? English : Russian;

    public override string ToString() => Russian;

    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => For(provider is CultureInfo culture && culture.TwoLetterISOLanguageName == "en");

    [return: NotNullIfNotNull(nameof(value))]
    public static implicit operator LocalizedText?(string? value)
        => value is null ? null : new(value, value);

    public static LocalizedText operator +(LocalizedText? left, LocalizedText? right)
        => new(left?.Russian + right?.Russian, left?.English + right?.English);

    public static LocalizedText L(string key, params object?[] args)
    {
        var (russian, english) = TextResources.Values[key];
        return args.Length == 0 ? new(russian, english) : new(
            string.Format(RussianCulture, russian, args), string.Format(EnglishCulture, english, args));
    }

    public static LocalizedText Compose(FormattableString message)
        => new(message.ToString(RussianCulture), message.ToString(EnglishCulture));

    public static LocalizedText Join(string separator, IEnumerable<LocalizedText> values)
    {
        var messages = values.ToArray();
        return new(string.Join(separator, messages.Select(value => value.Russian)),
            string.Join(separator, messages.Select(value => value.English)));
    }

    public T AsException<T>(Func<string, T> create) where T : Exception
    {
        var exception = create(Russian);
        exception.Data[ExceptionTextKey] = this;
        return exception;
    }

    public static LocalizedText Describe(Exception exception)
    {
        if (exception.Data[ExceptionTextKey] is LocalizedText message) return message;

        // Translate the Windows message we can identify without modifying the path.
        var detail = exception.Message;
        if (exception is UnauthorizedAccessException)
        {
            var match = AccessDeniedPath.Match(detail);
            if (match.Success)
                return L("NativePathAccessDenied", match.Groups["path"].Value, match.Groups["punctuation"].Value);
        }

        return detail;
    }
}
