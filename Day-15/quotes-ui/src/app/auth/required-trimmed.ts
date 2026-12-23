import { AbstractControl, ValidationErrors } from '@angular/forms';

// Reactive Forms validator for the sign-in form, which stays on Reactive Forms
// in Piece 2 (only the Create Quote form is rebuilt with Signal Forms).
// POST /api/auth/login rejects blank values with string.IsNullOrWhiteSpace,
// so "   " must fail too, unlike Validators.required.
export function requiredTrimmed(control: AbstractControl): ValidationErrors | null {
  const value: unknown = control.value;
  return typeof value === 'string' && value.trim().length > 0 ? null : { requiredTrimmed: true };
}
