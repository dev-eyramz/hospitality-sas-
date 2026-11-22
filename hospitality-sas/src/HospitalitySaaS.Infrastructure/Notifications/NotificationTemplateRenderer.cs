using System.Text;
using System.Text.RegularExpressions;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Deliberately minimal token-substitution engine — {{variableName}}
/// placeholders only, no conditionals/loops/partials. A hand-rolled
/// regex replace rather than pulling in Handlebars.Net/Scriban/etc.,
/// same "no new package that can't be verified with `dotnet restore`
/// in this environment" posture as SmtpEmailSender's MailKit note.
/// Templates in this codebase (see the seed data in
/// 056_notifications.sql) never need more than variable substitution,
/// so the extra surface area of a full template language would be
/// unused complexity, not a missing feature.
///
/// Unknown placeholders render as an empty string rather than
/// throwing or leaving the literal "{{foo}}" in the output — a
/// missing data key is far more likely to be a minor upstream
/// omission (e.g. a new template added a field the publisher forgot
/// to pass) than something that should break notification delivery
/// entirely.
/// </summary>
public static class NotificationTemplateRenderer
{
    private static readonly Regex TokenPattern = new(@"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}", RegexOptions.Compiled);

    public static string Render(string template, IReadOnlyDictionary<string, string> data)
    {
        if (string.IsNullOrEmpty(template))
            return template;

        return TokenPattern.Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            return data.TryGetValue(key, out var value) ? value : string.Empty;
        });
    }

    /// <summary>Every {{token}} name referenced by a template — used by NotificationTemplatesController's preview endpoint to tell an editor which variables a template expects.</summary>
    public static IReadOnlyList<string> ExtractTokens(string template)
    {
        if (string.IsNullOrEmpty(template))
            return Array.Empty<string>();

        return TokenPattern.Matches(template)
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();
    }
}
