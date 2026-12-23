using System.Text.Json;
using Json.Schema;
using redb.Route.Abstractions;
using redb.Route.Core;

namespace redb.Route.Validation;

/// <summary>
/// Validates JSON message bodies against a JSON Schema (draft 2020-12 and earlier).
/// Uses the <c>JsonSchema.Net</c> library internally.
/// <para>
/// The validator parses a string, a <see cref="T:byte[]"/> or a <see cref="Stream"/> body (UTF-8, or UTF-16 / UTF-32
/// by the byte order mark), takes a <see cref="JsonDocument"/> / <see cref="JsonElement"/> body directly, and
/// serializes any other object. A seekable stream is left where it was; a body stream that cannot seek is read into
/// memory once and its bytes become the body, so the next step still has the document; put <c>.StreamCaching()</c>
/// first for a large one.
/// </para>
/// </summary>
public sealed class JsonSchemaValidator : IMessageValidator
{
    private readonly JsonSchema _schema;
    private readonly EvaluationOptions _options;

    /// <summary>Creates a validator from a pre-parsed <see cref="JsonSchema"/>.</summary>
    /// <param name="schema">The JSON Schema to validate against.</param>
    public JsonSchemaValidator(JsonSchema schema)
    {
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true
        };
    }

    /// <summary>Creates a validator from a JSON Schema string.</summary>
    /// <param name="schemaJson">JSON Schema as a string.</param>
    public JsonSchemaValidator(string schemaJson)
        : this(JsonSchema.FromText(schemaJson ?? throw new ArgumentNullException(nameof(schemaJson))))
    {
    }

    /// <summary>
    /// Reads a body stream that cannot seek asynchronously first (Kestrel's request body allows no synchronous reads),
    /// then validates. <see cref="IMessageValidator.ValidateAsync"/> carries no cancellation token, so the read ends with
    /// the stream: a request body fails it when the client goes away.
    /// </summary>
    public async Task<ValidationResult> ValidateAsync(IExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange, nameof(exchange));
        await ForwardOnlyBody.BufferAsync(exchange, CancellationToken.None).ConfigureAwait(false);
        return Validate(exchange);
    }

    /// <inheritdoc />
    public ValidationResult Validate(IExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange, nameof(exchange));

        JsonDocument doc;
        // A stream that cannot seek is read once; its bytes become the body, so the next step still has the document.
        var body = ForwardOnlyBody.Readable(exchange, exchange.In.Body);

        if (body is null)
            return ValidationResult.Failure("Message body is null");

        if (body is JsonDocument jdoc)
        {
            doc = jdoc;
        }
        else if (body is JsonElement jel)
        {
            // Wrap JsonElement into JsonDocument via serialization round-trip
            doc = JsonDocument.Parse(jel.GetRawText());
        }
        else if (body is string or byte[] or Stream)
        {
            try
            {
                doc = body switch
                {
                    string str => JsonDocument.Parse(str),
                    byte[] bytes => JsonDocument.Parse(JsonBytes.Utf8(bytes)),
                    _ => JsonDocument.Parse(JsonBytes.Utf8((Stream)body)),
                };
            }
            catch (Exception ex) when (ex is JsonException or System.Text.DecoderFallbackException)
            {
                return ValidationResult.Failure($"Invalid JSON: {ex.Message}");
            }
        }
        else
        {
            // Serialize POCO to JSON first
            try
            {
                var json = JsonSerializer.Serialize(body, body.GetType());
                doc = JsonDocument.Parse(json);
            }
            catch (Exception ex)
            {
                return ValidationResult.Failure($"Cannot serialize body to JSON: {ex.Message}");
            }
        }

        var result = _schema.Evaluate(doc, _options);

        if (result.IsValid)
            return ValidationResult.Success();

        var errors = new List<string>();
        if (result.Details != null)
        {
            foreach (var detail in result.Details)
            {
                if (detail.HasErrors && detail.Errors != null)
                {
                    foreach (var error in detail.Errors)
                    {
                        errors.Add($"{detail.InstanceLocation}: {error.Value}");
                    }
                }
            }
        }

        if (errors.Count == 0)
            errors.Add("JSON Schema validation failed");

        return ValidationResult.Failure(errors);
    }
}
