import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

// Mirrors QuotesApi (Day-12/piece2) Quote.MaxAuthorLength and Quote.MaxTextLength.
// Quote.Create() trims both values and requires 1..max characters after trimming.
export const AUTHOR_MAX_LENGTH = 200;
export const TEXT_MAX_LENGTH = 1000;

// QuoteRequestValidator: string.IsNullOrWhiteSpace(value) -> "... is required."
// Empty and whitespace-only values both fail, unlike Validators.required,
// which accepts "   ".
export function requiredTrimmed(control: AbstractControl): ValidationErrors | null {
  const value: unknown = control.value;
  return typeof value === 'string' && value.trim().length > 0 ? null : { requiredTrimmed: true };
}

// Quote.Create(): trimmed.Length > max -> "... must be between 1 and {max} characters."
// The length is measured after trimming, so surrounding spaces do not count.
// Not Validators.maxLength (or the maxlength attribute), which count the raw value.
export function maxTrimmedLength(max: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const value: unknown = control.value;
    if (typeof value !== 'string') {
      return null;
    }
    const actual = value.trim().length;
    return actual > max ? { maxTrimmedLength: { max, actual } } : null;
  };
}
