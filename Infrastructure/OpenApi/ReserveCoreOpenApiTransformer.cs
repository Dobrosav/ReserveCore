using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ReserveCore.Infrastructure.OpenApi;

public sealed class ReserveCoreOpenApiTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "ReserveCore API",
            Version = "v1",
            Description = "RESTful resource and time-slot reservation API with MySQL row-level locking, Idempotency-Key support, dynamic slot calculation, and RFC 7807 ProblemDetails."
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Paste the JWT token returned by /api/auth/login or /api/auth/register."
        };

        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("Bearer", document)] = []
        });

        return Task.CompletedTask;
    }
}
