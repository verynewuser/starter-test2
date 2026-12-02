using CardControl.Api.Auth;
using CardControl.Api.Endpoints;
using CardControl.Api.Errors;
using CardControl.Core.UseCases;
using CardControl.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<ChangeCardLockHandler>();
builder.Services.AddCardControlAuthentication(builder.Configuration);

builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    // Bodyless 401/403 from the auth middleware get problem details too, with the same `code` convention as other errors.
    ctx.ProblemDetails.Extensions.TryAdd("code", ctx.ProblemDetails.Status switch
    {
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "NotFound",
        405 => "MethodNotAllowed",
        415 => "UnsupportedMediaType",
        _ => "Error",
    });
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapCardEndpoints();

app.Run();

public partial class Program;
