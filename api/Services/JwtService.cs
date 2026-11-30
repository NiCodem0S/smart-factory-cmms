using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Services
{
    public class JwtTokenService : IJwtTokenService
    {
        private readonly IConfiguration _configuration;
        private readonly IDemoModeService? _demoMode;

        public JwtTokenService(IConfiguration configuration, IDemoModeService? demoMode = null)
        {
            _configuration = configuration;
            _demoMode = demoMode;
        }

        public string GenerateToken(User user)
        {
            var secretKey = _configuration["Jwt:SecretKey"]
                ?? throw new InvalidOperationException("JWT SecretKey is not configured in appsettings.json.");
            JwtSecretValidator.Validate(secretKey, isDevelopment: true);

            var issuer = _configuration["Jwt:Issuer"];
            var audience = _configuration["Jwt:Audience"];
            if (!double.TryParse(_configuration["Jwt:AccessTokenExpiryInMinutes"], out var expiryInMinutes) || expiryInMinutes <= 0)
            {
                throw new InvalidOperationException("Configuration error: 'Jwt:AccessTokenExpiryInMinutes' is missing or invalid in appsettings.json.");
            }

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey.Trim()));
            var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var nowUtc = DateTimeOffset.UtcNow;

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Email, user.Email),
                new(ClaimTypes.Name, user.FullName),
                new(ClaimTypes.Role, user.Role.ToString()),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new(JwtRegisteredClaimNames.Iat, nowUtc.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
            };

            if (user.FactoryHallId.HasValue)
            {
                claims.Add(new Claim("hallId", user.FactoryHallId.Value.ToString()));
            }

            if (_demoMode is not null && user.Role == Helpers.Enums.UserRole.SuperAdmin && _demoMode.IsOwnerEmail(user.Email))
            {
                claims.Add(new Claim("demo_owner", "true"));
            }

            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(claims),
                NotBefore = nowUtc.UtcDateTime,
                IssuedAt = nowUtc.UtcDateTime,
                Expires = nowUtc.AddMinutes(expiryInMinutes).UtcDateTime,
                Issuer = issuer,
                Audience = audience,
                SigningCredentials = credentials
            };

            var tokenHandler = new JwtSecurityTokenHandler();
            var token = tokenHandler.CreateToken(tokenDescriptor);

            return tokenHandler.WriteToken(token);
        }
    }
}
