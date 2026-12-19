namespace QuotesApi.Validation;

/// <summary>
/// Validates an incoming create-quote request. Returns the validation errors
/// keyed by field name; an empty dictionary means the request is valid.
/// </summary>
public interface IQuoteRequestValidator
{
    Dictionary<string, string[]> Validate(CreateQuoteRequest request);
}
