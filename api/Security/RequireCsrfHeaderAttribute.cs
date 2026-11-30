using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace SmartFactoryCMMS.Api.Security;

/// Defends cookie-authenticated endpoints (e.g. /api/auth/refresh, /api/auth/logout, /api/auth/sessions/*)
/// against same-site subdomain CSRF attacks by requiring an explicit custom header on browser-originated requests.
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequireCsrfHeaderAttribute : ActionFilterAttribute
{
    public const string HeaderName = "X-Requested-With";
    public const string ExpectedValue = "SmartFactoryCMMS";

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var headers = context.HttpContext.Request.Headers;
        var isBrowserRequest = headers.ContainsKey("Origin") || headers.ContainsKey("Sec-Fetch-Site");

        if (isBrowserRequest)
        {
            if (!headers.TryGetValue(HeaderName, out var values) ||
                !string.Equals(values.FirstOrDefault(), ExpectedValue, StringComparison.Ordinal))
            {
                context.Result = new ObjectResult(new { message = "Missing or invalid anti-CSRF header." })
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
                return;
            }
        }

        base.OnActionExecuting(context);
    }
}
