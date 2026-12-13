namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Security;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using WatsonWebserver.Core;

    /// <summary>
    /// S20.3: CORS on the S3 listener from <c>S3.CorsOrigins</c>, with Warden's rules (<see cref="S3Cors"/>). It runs in
    /// the webserver's pre-routing step, before S3Server parses or authenticates the request, so a preflight needs no
    /// signature and every answer to a listed origin, errors included, carries the CORS headers.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Methods-Cors

        /// <summary>
        /// Answer preflights and add CORS headers when <c>S3.CorsOrigins</c> lists any origin; with none, nothing is
        /// wired and the listener sends no CORS, as before.
        /// </summary>
        private void WireCors(S3Server server)
        {
            List<string> origins = new List<string>();
            foreach (string entry in _Settings.CorsOrigins)
            {
                if (!String.IsNullOrWhiteSpace(entry)) origins.Add(entry.Trim());
            }

            if (origins.Count == 0) return;
            IReadOnlyCollection<string> allowed = origins.AsReadOnly();
            server.Webserver.Routes.PreRouting = ctx => CorsPreRoutingAsync(ctx, allowed);
        }

        /// <summary>
        /// A preflight (<c>OPTIONS</c> with <c>Origin</c> and <c>Access-Control-Request-Method</c>) is answered here: 200
        /// with the CORS headers when <see cref="S3Cors.EvaluatePreflight"/> allows it, otherwise 403 AccessForbidden with
        /// Amazon S3's message and no CORS headers. Any other request from an allowed origin gets the ordinary CORS
        /// headers and goes on to S3Server; from another origin, or without one, it goes on unchanged.
        /// </summary>
        private static async Task CorsPreRoutingAsync(HttpContextBase ctx, IReadOnlyCollection<string> allowed)
        {
            string? origin = ctx.Request.Headers.Get("Origin");
            if (String.IsNullOrEmpty(origin)) return;

            string? requestMethod = ctx.Request.Headers.Get("Access-Control-Request-Method");
            if (ctx.Request.Method == HttpMethod.OPTIONS && !String.IsNullOrEmpty(requestMethod))
            {
                string requestId = Guid.NewGuid().ToString("N").Substring(0, 16).ToUpperInvariant();
                ctx.Response.Headers.Set("x-amz-request-id", requestId);
                NameValueCollection? headers = S3Cors.EvaluatePreflight(allowed, origin, requestMethod, ctx.Request.Headers.Get("Access-Control-Request-Headers"));
                if (headers == null)
                {
                    string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                        + "<Error><Code>" + S3Cors.ForbiddenCode + "</Code><Message>" + SecurityElement.Escape(S3Cors.ForbiddenMessage) + "</Message>"
                        + "<Method>" + (SecurityElement.Escape(requestMethod.Trim()) ?? String.Empty) + "</Method>"
                        + "<RequestId>" + requestId + "</RequestId></Error>";
                    ctx.Response.StatusCode = 403;
                    ctx.Response.ContentType = "application/xml";
                    await ctx.Response.Send(xml).ConfigureAwait(false);
                    return;
                }

                foreach (string? key in headers.AllKeys)
                {
                    if (key != null) ctx.Response.Headers.Set(key, headers.Get(key));
                }

                ctx.Response.StatusCode = 200;
                await ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            S3Cors.Apply(ctx.Response.Headers, allowed, origin, S3Cors.ExposedHeaders);
        }

        #endregion
    }
}
