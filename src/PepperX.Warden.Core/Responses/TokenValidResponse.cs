namespace PepperX.Warden.Core.Responses
{
    /// <summary>
    /// <c>GET /v1.0/token</c> for a valid token.
    /// </summary>
    public class TokenValidResponse
    {
        /// <summary>
        /// Always true; an invalid token is a 401.
        /// </summary>
        public bool Valid { get; set; } = true;
    }
}
