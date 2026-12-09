using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace CustomerImport.Api.Documentation;

/// <summary>
/// Fills two gaps the generator leaves, for the document only (no routing or binding is touched):
/// the upload route reads the raw request, so its multipart body is described here (Scalar builds its file picker
/// from it), the numeric query parameters are bound as text, so they are declared as integers here, and the export's
/// delimiter parameter is bound as text, so its two accepted values are listed here.
/// </summary>
internal sealed class UploadAndPagingDocsTransformer : IOpenApiOperationTransformer
{
    private const string UploadOperationId = "UploadImport";

    private const string DelimiterParameter = "delimiter";

    private static readonly string[] _integerParameters = ["page", "pageSize", "cursor", "limit"];

    public Task TransformAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.OperationId == UploadOperationId)
        {
            operation.RequestBody = CreateUploadBody();
        }

        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            if (parameter.In == ParameterLocation.Query && _integerParameters.Contains(parameter.Name, StringComparer.Ordinal))
            {
                parameter.Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" };
            }
            else if (parameter.In == ParameterLocation.Query && parameter.Name == DelimiterParameter)
            {
                parameter.Schema = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    Enum = [JsonValue.Create("comma"), JsonValue.Create("semicolon")],
                    Default = JsonValue.Create("comma"),
                };
            }
        }

        return Task.CompletedTask;
    }

    private static OpenApiRequestBody CreateUploadBody() => new()
    {
        Required = true,
        Content = new Dictionary<string, OpenApiMediaType>
        {
            ["multipart/form-data"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["file"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" },
                    },
                    Required = new HashSet<string> { "file" },
                },
            },
        },
    };
}
