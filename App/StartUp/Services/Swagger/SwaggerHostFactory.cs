using App.StartUp.Options.Auth;
using App.StartUp.Options.Swagger;

namespace App.StartUp.Services.Swagger;

// Used by `dotnet swagger tofile` (Swashbuckle CLI) in CI's API check. It builds only the API
// document, so it needs no config, secrets, database or cache. Controllers are read, not created.
public static class SwaggerHostFactory
{
  public static IHost CreateHost()
  {
    // Controllers are found in the application's assembly; under the CLI that is not the entry one.
    var builder = WebApplication.CreateBuilder(
      new WebApplicationOptions { ApplicationName = typeof(SwaggerHostFactory).Assembly.GetName().Name });
    builder.Services.Configure<OpenApiOption>(o => o.Title = "Alcohol Zinc API");
    builder.Services.AddApiDocumentService(new AuthOption { Enabled = true });
    return builder.Build();
  }
}
