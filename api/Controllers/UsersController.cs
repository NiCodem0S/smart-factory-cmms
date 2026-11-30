using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Repositories.Abstract;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers
{
    [Authorize(Roles = nameof(UserRole.SuperAdmin))]
    [Route("api/[controller]")]
    [ApiController]
    public class UsersController : ControllerBase
    {
        private readonly IUserRepository _userRepository;
        private readonly IUserContext? _userContext;
        private readonly IDemoModeService _demoMode;

        public UsersController(
            IUserRepository userRepository,
            IUserContext? userContext = null,
            IDemoModeService? demoMode = null)
        {
            _userRepository = userRepository;
            _userContext = userContext;
            _demoMode = demoMode ?? DemoModeService.Disabled;
        }

        [HttpGet]
        public async Task<ActionResult<List<UserDto>>> GetUsers(
            [FromQuery] UserRole? role = null,
            [FromQuery] Guid? hallId = null,
            CancellationToken ct = default)
        {
            var users = await _userRepository.GetUsersAsync(role, hallId, ct);
            if (_userContext is not null)
            {
                users = users.Where(u => !_demoMode.ShouldHideUser(u.Email, _userContext)).ToList();
            }
            return Ok(users);
        }

        [HttpGet("{id}")]
        public async Task<ActionResult<UserDto>> GetUserById(Guid id, CancellationToken ct = default)
        {
            var user = await _userRepository.GetUserProfileAsync(id, ct);

            if (user == null || (_userContext is not null && _demoMode.ShouldHideUser(user.Email, _userContext)))
            {
                return NotFound(new { message = $"User with ID {id} not found." });
            }

            return Ok(user);
        }
    }
}
