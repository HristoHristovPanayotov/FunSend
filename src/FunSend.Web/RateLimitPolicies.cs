namespace FunSend.Web;

/// <summary>
/// Names of the rate limiting policies, as constants so that the registration
/// in Program and the attributes on the controllers cannot drift apart.
/// </summary>
public static class RateLimitPolicies
{
    /// <summary>Actions that write: comments, reports, likes, follows.</summary>
    public const string Writes = "writes";
}
