namespace RPM.Desktop.Services.Account;

/// <summary>
/// What comes back from a provider's consent page when a person links their Dropbox or OneDrive. The
/// accounts service hands it to the app as <c>link</c>, <c>linkState</c> and <c>linkCode</c>, or as
/// <c>linkError</c> when the person refused: to <c>rpm://storage?…</c> on macOS, and to
/// <c>http://127.0.0.1:{port}/storage?…</c> on Windows and Linux.
/// </summary>
public abstract record StorageReturn
{
    private StorageReturn() { }

    /// <summary>The person agreed. <paramref name="Value"/> is the provider's one-time code, which only
    /// the accounts service can use, and only together with <paramref name="State"/>.</summary>
    public sealed record Code(string State, string Value) : StorageReturn;

    /// <summary>The person refused at the provider, or the provider gave no code.</summary>
    public sealed record Refused : StorageReturn;

    /// <summary>The person closed the sheet before the provider answered.</summary>
    public sealed record Closed : StorageReturn;

    /// <summary>The browser did not come back in time.</summary>
    public sealed record TimedOut : StorageReturn;

    /// <summary>What a query such as <c>link=dropbox&amp;linkState=…&amp;linkCode=…</c> brings back for
    /// <paramref name="provider"/>, or null when it is about another provider or is not an answer at
    /// all.</summary>
    public static StorageReturn? FromQuery(string query, string provider)
    {
        string? link = null, state = null, code = null, error = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0) continue;
            var value = Uri.UnescapeDataString(pair[(equals + 1)..]);
            switch (pair[..equals])
            {
                case "link": link = value; break;
                case "linkState": state = value; break;
                case "linkCode": code = value; break;
                case "linkError": error = value; break;
            }
        }

        if (error == provider)
            return new Refused();
        return link == provider && !string.IsNullOrEmpty(state) && !string.IsNullOrEmpty(code)
            ? new Code(state, code)
            : null;
    }

    /// <summary>What the macOS sheet's callback address (<c>rpm://storage?…</c>) brings back. An address
    /// that carries no answer for <paramref name="provider"/> counts as refused: the sheet closed on it,
    /// and there is no code to finish the link with.</summary>
    public static StorageReturn FromCallback(string callbackUrl, string provider) =>
        Uri.TryCreate(callbackUrl, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, MacWebAuth.CallbackScheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, "storage", StringComparison.OrdinalIgnoreCase)
        && FromQuery(uri.Query.TrimStart('?'), provider) is { } back
            ? back
            : new Refused();
}
