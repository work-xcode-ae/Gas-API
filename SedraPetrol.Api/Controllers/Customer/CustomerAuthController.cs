using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SedraPetrol.Api.Security;

namespace SedraPetrol.Api.Controllers.Customer;

/// <summary>Customer mobile app: sign in with email and password; a code sent by email sets the first password or replaces a forgotten one.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/customer/auth")]
public class CustomerAuthController : ControllerBase
{
    private readonly CustomerAuthService _auth;
    public CustomerAuthController(CustomerAuthService auth) => _auth = auth;

    public record LoginInput(string? Email, string? Password);
    public record EmailInput(string? Email);
    public record ResetInput(string? Email, string? Code, string? NewPassword);
    public record RefreshInput(string? RefreshToken);

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginInput input) => Ok(await _auth.LoginAsync(input.Email, input.Password));

    /// <summary>Emails a 6-digit code. Always 202, whether or not the email belongs to a customer.</summary>
    [HttpPost("send-code")]
    public async Task<IActionResult> SendCode([FromBody] EmailInput input)
    {
        await _auth.SendCodeAsync(input.Email);
        return Accepted();
    }

    /// <summary>Sets the password with the emailed code and signs in.</summary>
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetInput input) => Ok(await _auth.ResetPasswordAsync(input.Email, input.Code, input.NewPassword));

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshInput input) => Ok(await _auth.RefreshAsync(input.RefreshToken));

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshInput input)
    {
        await _auth.LogoutAsync(input.RefreshToken);
        return NoContent();
    }
}
