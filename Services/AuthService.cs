using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ReserveCore.Data;
using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Enums;
using ReserveCore.Domain.Exceptions;
using ReserveCore.DTOs;
using ReserveCore.Infrastructure.Security;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Services;

public sealed class AuthService(
    AppDbContext db,
    IPasswordHasher<User> passwordHasher,
    JwtTokenService jwtTokenService)
{
    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || !IsValidEmail(request.Email.Trim()))
        {
            throw new BadRequestDomainException("A valid email address is required.", "invalid_email");
        }

        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 150)
        {
            throw new BadRequestDomainException("FullName is required and must be at most 150 characters.", "invalid_full_name");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
        {
            throw new BadRequestDomainException("Password must be at least 8 characters long.", "weak_password");
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var exists = await db.Users.AnyAsync(u => u.Email == normalizedEmail, ct);
        if (exists)
        {
            throw new ConflictDomainException($"A user with email '{normalizedEmail}' already exists.", "email_already_exists");
        }

        var user = new User
        {
            Email = normalizedEmail,
            FullName = request.FullName.Trim(),
            Role = UserRole.User,
            CreatedAtUtc = UtcTimeHelper.UtcNowMicroseconds()
        };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        var (token, expiresAtUtc) = jwtTokenService.GenerateToken(user);
        return new AuthResponse(token, expiresAtUtc, ToDto(user));
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new UnauthorizedDomainException("Invalid email or password.");
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalizedEmail, ct);
        if (user is null)
        {
            throw new UnauthorizedDomainException("Invalid email or password.");
        }

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed)
        {
            throw new UnauthorizedDomainException("Invalid email or password.");
        }

        var (token, expiresAtUtc) = jwtTokenService.GenerateToken(user);
        return new AuthResponse(token, expiresAtUtc, ToDto(user));
    }

    private static bool IsValidEmail(string email)
    {
        if (email.Length > 255)
        {
            return false;
        }

        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static UserResponse ToDto(User user) => new(
        user.Id,
        user.Email,
        user.FullName,
        user.Role,
        user.CreatedAtUtc.AsUtc());
}
