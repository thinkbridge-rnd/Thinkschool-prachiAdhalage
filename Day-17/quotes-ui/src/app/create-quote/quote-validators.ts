import {
  ValidationError,
  maxLengthError,
  requiredError,
  schema,
  validate,
} from '@angular/forms/signals';
import { CreateQuoteRequest } from '../quote.model';

// Mirrors QuotesApi (Day-12/piece2) Quote.MaxAuthorLength and Quote.MaxTextLength.
// Quote.Create() trims both values and requires 1..max characters after trimming.
export const AUTHOR_MAX_LENGTH = 200;
export const TEXT_MAX_LENGTH = 1000;

export type QuoteField = keyof CreateQuoteRequest; // 'author' | 'text', nothing else

// Same wording as QuotesApi: QuoteRequestValidator ("... is required.") and
// Quote.Create() ("... must be between 1 and {max} characters.").
export const QUOTE_MESSAGES: Record<QuoteField, { required: string; length: string }> = {
  author: {
    required: 'Author is required.',
    length: `Author must be between 1 and ${AUTHOR_MAX_LENGTH} characters.`,
  },
  text: {
    required: 'Quote text is required.',
    length: `Quote text must be between 1 and ${TEXT_MAX_LENGTH} characters.`,
  },
};

// One rule for both fields, matching the API's order: missing first, then length.
//
// Why not the built-in required() and maxLength() from @angular/forms/signals
// (checked in the installed 21.2.28 code, not assumed):
// - required() treats only '', false and null as empty, so "   " passes.
//   The API rejects it (string.IsNullOrWhiteSpace).
// - maxLength() counts the raw value, and [formField] copies it to the input
//   as a native maxlength attribute, which stops typing at 200 raw characters.
//   The API trims first, so " " + 200 characters + " " is valid there.
// The error objects still use the standard kinds ('required', 'maxLength').
export function checkTrimmed(
  value: string,
  max: number,
  messages: { required: string; length: string },
): ValidationError.WithoutFieldTree | undefined {
  const trimmed = value.trim();
  if (trimmed.length === 0) {
    return requiredError({ message: messages.required });
  }
  if (trimmed.length > max) {
    return maxLengthError(max, { message: messages.length });
  }
  return undefined;
}

// The Signal Forms schema: validation rules bound to the model's paths.
export const quoteSchema = schema<CreateQuoteRequest>((path) => {
  validate(path.author, ({ value }) =>
    checkTrimmed(value(), AUTHOR_MAX_LENGTH, QUOTE_MESSAGES.author),
  );
  validate(path.text, ({ value }) => checkTrimmed(value(), TEXT_MAX_LENGTH, QUOTE_MESSAGES.text));
});
