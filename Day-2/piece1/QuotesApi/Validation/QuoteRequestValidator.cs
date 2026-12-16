namespace QuotesApi.Validation;

/// <summary>
/// Stateless validator for <see cref="CreateQuoteRequest"/>: it holds no
/// fields, so every call depends only on its argument.
/// </summary>
public sealed class QuoteRequestValidator : IQuoteRequestValidator
{
    public Dictionary<string, string[]> Validate(CreateQuoteRequest request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.Author))
            errors["author"] = ["Author is required."];

        if (string.IsNullOrWhiteSpace(request.Text))
            errors["text"] = ["Quote text is required."];

        return errors;
    }
}
