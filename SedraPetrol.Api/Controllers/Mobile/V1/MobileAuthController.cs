using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SedraPetrol.Api.Security;

namespace SedraPetrol.Api.Controllers.Mobile.V1;

/// <summary>
/// Customer mobile app sign-in (v1): email + password; a code sets the first password or replaces a forgotten one.
/// Only customers whose app access staff switched on (portal → customer → mobile app) can get a code or sign in.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/mobile/v1/auth")]
[Produces("application/json")]
[ApiExplorerSettings(GroupName = MobileApi.V1)]
public class MobileAuthController : ControllerBase
{
    private readonly MobileAuthService _auth;
    public MobileAuthController(MobileAuthService auth) => _auth = auth;

    public record LoginInput(string? Email, string? Password);
    public record EmailInput(string? Email);
    public record ResetInput(string? Email, string? Code, string? NewPassword);
    public record RefreshInput(string? RefreshToken);

    /// <summary>Returns {token, expiresAt, refreshToken, refreshExpiresAt}.</summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginInput input) => Ok(await _auth.LoginAsync(input.Email, input.Password));

    /// <summary>Sends a 6-digit code. Always 202, whether or not the email belongs to a customer with app access.</summary>
    [HttpPost("send-code")]
    public async Task<IActionResult> SendCode([FromBody] EmailInput input)
    {
        await _auth.SendCodeAsync(input.Email);
        return Accepted();
    }

    /// <summary>Sets the password with the code and signs in.</summary>
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetInput input) => Ok(await _auth.ResetPasswordAsync(input.Email, input.Code, input.NewPassword));

    /// <summary>New tokens; keep the new refresh token.</summary>
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshInput input) => Ok(await _auth.RefreshAsync(input.RefreshToken));

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshInput input)
    {
        await _auth.LogoutAsync(input.RefreshToken);
        return NoContent();
    }
}
