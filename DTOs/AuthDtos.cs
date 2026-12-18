using ReserveCore.Domain.Enums;

namespace ReserveCore.DTOs;

public sealed record RegisterRequest(string Email, string Password, string FullName);

public sealed record LoginRequest(string Email, string Password);

public sealed record UserResponse(
    int Id,
    string Email,
    string FullName,
    UserRole Role,
    DateTime CreatedAtUtc);

public sealed record AuthResponse(
    string Token,
    DateTime ExpiresAtUtc,
    UserResponse User);
