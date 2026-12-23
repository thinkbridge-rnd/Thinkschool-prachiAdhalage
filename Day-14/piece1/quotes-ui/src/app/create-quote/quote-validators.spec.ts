import { FormControl } from '@angular/forms';
import {
  AUTHOR_MAX_LENGTH,
  TEXT_MAX_LENGTH,
  maxTrimmedLength,
  requiredTrimmed,
} from './quote-validators';

describe('quote validators (mirror QuotesApi Quote.Create / QuoteRequestValidator)', () => {
  it('limits match Quote.MaxAuthorLength = 200 and Quote.MaxTextLength = 1000', () => {
    expect(AUTHOR_MAX_LENGTH).toBe(200);
    expect(TEXT_MAX_LENGTH).toBe(1000);
  });

  describe('requiredTrimmed (string.IsNullOrWhiteSpace)', () => {
    it.each(['', ' ', '   ', '\t\n '])('rejects %j', (value) => {
      expect(requiredTrimmed(new FormControl(value))).toEqual({ requiredTrimmed: true });
    });

    it('rejects null', () => {
      expect(requiredTrimmed(new FormControl(null))).toEqual({ requiredTrimmed: true });
    });

    it.each(['a', '  a  '])('accepts %j', (value) => {
      expect(requiredTrimmed(new FormControl(value))).toBeNull();
    });
  });

  describe('maxTrimmedLength (trimmed.Length > max)', () => {
    const max5 = maxTrimmedLength(5);

    it('accepts exactly max characters', () => {
      expect(max5(new FormControl('abcde'))).toBeNull();
    });

    it('rejects max + 1 characters and reports the lengths', () => {
      expect(max5(new FormControl('abcdef'))).toEqual({ maxTrimmedLength: { max: 5, actual: 6 } });
    });

    it('does not count spaces at the start or end (the API trims first)', () => {
      expect(max5(new FormControl('   abcde   '))).toBeNull();
    });

    it('counts spaces inside the value', () => {
      expect(max5(new FormControl('ab cde'))).not.toBeNull();
    });

    it('leaves an empty value to requiredTrimmed', () => {
      expect(max5(new FormControl(''))).toBeNull();
    });
  });
});
