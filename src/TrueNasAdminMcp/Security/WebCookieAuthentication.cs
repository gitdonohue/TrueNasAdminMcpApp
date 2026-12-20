namespace TrueNasAdminMcp.Security;

public static class WebCookieAuthentication
{
    public const string SchemeName = "WebSession";
    public const string TokenFingerprintClaim = "api_key_fingerprint";
    public const string LocalAdminSessionClaim = "local_admin_session";
    public const string TrueNasAdminSessionClaim = "truenas_admin_session";
}
