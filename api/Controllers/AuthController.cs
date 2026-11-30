using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Mappers;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Repositories.Abstract;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class AuthController : ControllerBase
    {
        private readonly IUserRepository _userRepository;
        private readonly IJwtTokenService _jwtTokenService;
        private readonly IPasswordHasher<User> _passwordHasher;
        private readonly IRefreshTokenService _refreshTokenService;
        private readonly IConfiguration _config;
        private readonly LoginLockoutService? _lockout;
        private readonly ISecurityStampService? _securityStamp;
        private readonly WsTicketService? _wsTickets;
        private readonly SecurityAuditLogger? _audit;
        private readonly IDemoModeService _demoMode;

        private const string RefreshTokenCookieName = "cmms_refresh_token";

        // Pre-computed dummy PBKDF2 hash used when an email does not exist so Login does not leak
        // account existence via response-time differences (timing oracle protection).
        private static readonly string DummyPasswordHash =
            new PasswordHasher<User>().HashPassword(new User { Id = Guid.Empty, Email = "dummy@local" }, "DummyTimingGuard!2026");

        public AuthController(
            IUserRepository userRepository,
            IJwtTokenService jwtTokenService,
            IPasswordHasher<User> passwordHasher,
            IRefreshTokenService refreshTokenService,
            IConfiguration config,
            LoginLockoutService? lockout = null,
            ISecurityStampService? securityStamp = null,
            WsTicketService? wsTickets = null,
            SecurityAuditLogger? audit = null,
            IDemoModeService? demoMode = null)
        {
            _userRepository = userRepository;
            _jwtTokenService = jwtTokenService;
            _passwordHasher = passwordHasher;
            _refreshTokenService = refreshTokenService;
            _config = config;
            _lockout = lockout;
            _securityStamp = securityStamp;
            _wsTickets = wsTickets;
            _audit = audit;
            _demoMode = demoMode ?? DemoModeService.Disabled;
        }

        private void ApplyDemoFlags(UserDto dto)
        {
            dto.DemoModeEnabled = _demoMode.IsEnabled;
            dto.IsDemoOwner = dto.Role == Helpers.Enums.UserRole.SuperAdmin && _demoMode.IsOwnerEmail(dto.Email);
        }

        private void SetRefreshTokenCookie(string refreshToken)
        {
            if (!int.TryParse(_config["Jwt:RefreshTokenExpiryInDays"], out var expiryDays) || expiryDays <= 0)
            {
                throw new InvalidOperationException("Configuration error: 'Jwt:RefreshTokenExpiryInDays' is missing or invalid in appsettings.json.");
            }

            var cookieOptions = new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/api/auth",
                Expires = DateTimeOffset.UtcNow.AddDays(expiryDays)
            };

            Response.Cookies.Append(RefreshTokenCookieName, refreshToken, cookieOptions);
        }

        private void DeleteRefreshTokenCookie()
        {
            Response.Cookies.Delete(RefreshTokenCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/api/auth"
            });
        }

        [HttpPost("login")]
        [EnableRateLimiting("auth-login")]
        public async Task<ActionResult<LoginResponseDto>> Login([FromBody] LoginDto loginDto, CancellationToken ct = default)
        {
            var normalizedEmail = (loginDto.Email ?? string.Empty).Trim().ToLowerInvariant();
            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

            if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrEmpty(loginDto.Password))
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            if (_lockout is not null)
            {
                var (isLockedOut, retryAfterSeconds) = _lockout.CheckLockout(normalizedEmail, ipAddress);
                if (isLockedOut)
                {
                    Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
                    _audit?.Record("auth.login", "locked_out", normalizedEmail, normalizedEmail, ipAddress, $"retryAfter={retryAfterSeconds}s");
                    return StatusCode(StatusCodes.Status429TooManyRequests, new
                    {
                        message = $"Too many failed sign-in attempts. Please wait {retryAfterSeconds} seconds before trying again.",
                        retryAfterSeconds
                    });
                }
            }

            var user = await _userRepository.GetUserByEmailAsync(normalizedEmail, ct);

            if (user == null || !user.IsActive)
            {
                // Run constant-cost PBKDF2 verification against a dummy hash to prevent account enumeration by timing.
                _passwordHasher.VerifyHashedPassword(new User(), DummyPasswordHash, loginDto.Password);
                return HandleFailedLogin(normalizedEmail, ipAddress, "account_missing_or_inactive");
            }

            var verificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, loginDto.Password);

            if (verificationResult == PasswordVerificationResult.Failed)
            {
                return HandleFailedLogin(normalizedEmail, ipAddress, "bad_password");
            }

            _lockout?.RecordSuccess(normalizedEmail, ipAddress);

            var token = _jwtTokenService.GenerateToken(user);
            var userAgent = Request.Headers.UserAgent.ToString();

            var rawRefreshToken = _refreshTokenService.GenerateRawToken();
            await _refreshTokenService.CreateRefreshTokenAsync(user.Id, rawRefreshToken, ipAddress, userAgent, ct);

            SetRefreshTokenCookie(rawRefreshToken);
            _audit?.Record("auth.login", "success", user.Email, user.Id.ToString(), ipAddress, user.Role.ToString());

            var userDto = user.ToDto();
            ApplyDemoFlags(userDto);

            return Ok(new LoginResponseDto
            {
                Token = token,
                User = userDto
            });
        }

        private ActionResult<LoginResponseDto> HandleFailedLogin(string normalizedEmail, string? ipAddress, string reason)
        {
            if (_lockout is not null)
            {
                var (isNowLockedOut, retryAfterSeconds, failures) = _lockout.RecordFailure(normalizedEmail, ipAddress);
                _audit?.Record("auth.login", "failed", normalizedEmail, normalizedEmail, ipAddress, $"{reason};failures={failures}");
                if (isNowLockedOut)
                {
                    Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
                    return StatusCode(StatusCodes.Status429TooManyRequests, new
                    {
                        message = $"Too many failed sign-in attempts. Please wait {retryAfterSeconds} seconds before trying again.",
                        retryAfterSeconds
                    });
                }
            }
            else
            {
                _audit?.Record("auth.login", "failed", normalizedEmail, normalizedEmail, ipAddress, reason);
            }

            return Unauthorized(new { message = "Invalid email or password." });
        }

        [HttpPost("refresh")]
        [EnableRateLimiting("auth-refresh")]
        [RequireCsrfHeader]
        public async Task<ActionResult<LoginResponseDto>> Refresh(CancellationToken ct)
        {
            if (!Request.Cookies.TryGetValue(RefreshTokenCookieName, out var rawRefreshToken) || string.IsNullOrEmpty(rawRefreshToken))
            {
                return Unauthorized(new { message = "Refresh token is missing." });
            }

            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
            var userAgent = Request.Headers.UserAgent.ToString();

            var (success, newRawToken, user, errorMessage) = await _refreshTokenService.RotateRefreshTokenAsync(
                rawRefreshToken, ipAddress, userAgent, ct);

            if (!success || user == null || newRawToken == null)
            {
                DeleteRefreshTokenCookie();
                _audit?.Record("auth.refresh", "failed", null, null, ipAddress, errorMessage);
                return Unauthorized(new { message = errorMessage ?? "Failed to refresh token." });
            }

            SetRefreshTokenCookie(newRawToken);

            var newAccessToken = _jwtTokenService.GenerateToken(user);
            var userDto = user.ToDto();
            ApplyDemoFlags(userDto);
            return Ok(new LoginResponseDto
            {
                Token = newAccessToken,
                User = userDto
            });
        }

        [HttpPost("logout")]
        [EnableRateLimiting("auth-refresh")]
        [RequireCsrfHeader]
        public async Task<IActionResult> Logout(CancellationToken ct = default)
        {
            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

            if (Request.Cookies.TryGetValue(RefreshTokenCookieName, out var rawRefreshToken) && !string.IsNullOrEmpty(rawRefreshToken))
            {
                await _refreshTokenService.RevokeRefreshTokenAsync(rawRefreshToken, ct);
            }

            // Immediately revoke the caller's current Access Token (JTI) if provided
            if (_securityStamp is not null && User.Identity?.IsAuthenticated == true)
            {
                var jti = User.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
                var expClaim = User.FindFirst(JwtRegisteredClaimNames.Exp)?.Value;
                if (!string.IsNullOrWhiteSpace(jti))
                {
                    var ttl = TimeSpan.FromMinutes(10);
                    if (long.TryParse(expClaim, out var expUnix))
                    {
                        var remaining = DateTimeOffset.FromUnixTimeSeconds(expUnix) - DateTimeOffset.UtcNow;
                        if (remaining > TimeSpan.Zero) ttl = remaining;
                    }
                    await _securityStamp.RevokeTokenIdAsync(jti, ttl, ct);
                }
            }

            DeleteRefreshTokenCookie();
            _audit?.Record("auth.logout", "success", User.FindFirst(ClaimTypes.Email)?.Value, User.FindFirst(ClaimTypes.NameIdentifier)?.Value, ipAddress);
            return Ok(new { message = "Logged out successfully." });
        }

        /// Issues a single-use, 30-second opaque ticket for SignalR WebSocket negotiation so raw JWT
        /// Access Tokens never appear in query strings or reverse-proxy access logs.
        [Authorize]
        [HttpPost("ws-ticket")]
        [EnableRateLimiting("auth-refresh")]
        public IActionResult IssueWebSocketTicket()
        {
            if (_wsTickets is null)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "WebSocket ticket service unavailable." });
            }

            var authHeader = Request.Headers.Authorization.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return Unauthorized(new { message = "Missing bearer token." });
            }

            var rawToken = authHeader["Bearer ".Length..].Trim();
            if (string.IsNullOrEmpty(rawToken))
            {
                return Unauthorized(new { message = "Missing bearer token." });
            }

            var ticket = _wsTickets.IssueTicket(rawToken);
            return Ok(new { ticket, expiresInSeconds = (int)WsTicketService.TicketLifetime.TotalSeconds });
        }

        [Authorize]
        [HttpGet("me")]
        public async Task<ActionResult<UserDto>> GetCurrentUser(CancellationToken ct = default)
        {
            var userIdString = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(userIdString) || !Guid.TryParse(userIdString, out var userId))
            {
                return Unauthorized(new { message = "User not authenticated." });
            }

            var userProfile = await _userRepository.GetUserProfileAsync(userId, ct);

            if (userProfile == null)
            {
                return NotFound(new { message = "User not found." });
            }

            ApplyDemoFlags(userProfile);
            return Ok(userProfile);
        }
    }
}
