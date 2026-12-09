using Scalar.AspNetCore;

namespace CustomerImport.Api.Documentation;

public static class ApiDocsExtensions
{
    /// <summary>Configuration key: true publishes the OpenAPI document and the Scalar page (off by default).</summary>
    public const string ExposeDocsKey = "Api:ExposeDocs";

    public static IServiceCollection AddApiDocs(this IServiceCollection services)
    {
        services.AddOpenApi(options => options
            .AddDocumentTransformer<BearerSecuritySchemeTransformer>()
            .AddOperationTransformer<BearerSecurityRequirementTransformer>()
            .AddOperationTransformer<UploadAndPagingDocsTransformer>());
        return services;
    }

    /// <summary>
    /// /openapi/v1.json and the Scalar page at /scalar, only when Api:ExposeDocs is true. Anonymous, so a reviewer can
    /// open the page first and paste a token into it afterwards.
    /// </summary>
    public static WebApplication MapApiDocs(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>(ExposeDocsKey))
        {
            app.MapOpenApi().AllowAnonymous();
            app.MapScalarApiReference().AllowAnonymous();
        }

        return app;
    }
}
