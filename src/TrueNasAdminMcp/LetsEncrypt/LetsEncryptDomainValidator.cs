using System.Globalization;
using System.Net;
using System.Net.Mail;

namespace TrueNasAdminMcp.LetsEncrypt;

public static class LetsEncryptDomainValidator
{
    public static string NormalizeDomain(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Enter a public DNS domain name for the certificate.");
        }

        var candidate = input.Trim().TrimEnd('.');
        if (candidate.Contains('*', StringComparison.Ordinal) || IPAddress.TryParse(candidate.Trim('[', ']'), out _))
        {
            throw new ArgumentException("Enter a single public DNS hostname (for example mcp.example.com). Wildcards and IP addresses are not supported.");
        }

        string ascii;
        try
        {
            ascii = new IdnMapping().GetAscii(candidate).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            throw new ArgumentException("Enter a valid public DNS domain name, such as mcp.example.com.");
        }

        if (ascii.Length is < 4 or > 253 || !ascii.Contains('.', StringComparison.Ordinal))
        {
            throw new ArgumentException("Enter a fully qualified public DNS domain name, such as mcp.example.com.");
        }

        if (ascii is "localhost" || ascii.EndsWith(".local", StringComparison.Ordinal) ||
            ascii.EndsWith(".localhost", StringComparison.Ordinal) || ascii.EndsWith(".internal", StringComparison.Ordinal))
        {
            throw new ArgumentException("Let's Encrypt cannot issue certificates for local-only names. Use a public DNS domain name that resolves to this network.");
        }

        foreach (var label in ascii.Split('.'))
        {
            if (label.Length is < 1 or > 63 || label.StartsWith('-') || label.EndsWith('-') ||
                label.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            {
                throw new ArgumentException("Enter a valid public DNS domain name, such as mcp.example.com.");
            }
        }

        if (Uri.CheckHostName(ascii) != UriHostNameType.Dns)
        {
            throw new ArgumentException("Enter a valid public DNS domain name, such as mcp.example.com.");
        }

        return ascii;
    }

    public static string NormalizeEmail(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Enter a contact email address for the Let's Encrypt account.");
        }

        var email = input.Trim();
        if (email.Length > 254 || email.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Enter a valid contact email address for the Let's Encrypt account.");
        }

        try
        {
            var parsed = new MailAddress(email);
            var at = email.LastIndexOf('@');
            var domain = at > 0 ? email[(at + 1)..] : string.Empty;
            if (!string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase) ||
                parsed.DisplayName.Length > 0 ||
                at <= 0 || at != email.Length - 1 - domain.Length ||
                !domain.Contains('.', StringComparison.Ordinal) ||
                Uri.CheckHostName(domain) != UriHostNameType.Dns)
            {
                throw new ArgumentException("Enter a valid contact email address for the Let's Encrypt account.");
            }
        }
        catch (FormatException)
        {
            throw new ArgumentException("Enter a valid contact email address for the Let's Encrypt account.");
        }

        return email.ToLowerInvariant();
    }
}
