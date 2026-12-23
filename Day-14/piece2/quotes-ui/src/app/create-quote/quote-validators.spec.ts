import { Injector, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { form } from '@angular/forms/signals';
import { CreateQuoteRequest } from '../quote.model';
import {
  AUTHOR_MAX_LENGTH,
  QUOTE_MESSAGES,
  TEXT_MAX_LENGTH,
  checkTrimmed,
  quoteSchema,
} from './quote-validators';

describe('quote validation (Signal Forms)', () => {
  it('limits match Quote.MaxAuthorLength = 200 and Quote.MaxTextLength = 1000', () => {
    expect(AUTHOR_MAX_LENGTH).toBe(200);
    expect(TEXT_MAX_LENGTH).toBe(1000);
  });

  describe('checkTrimmed', () => {
    const messages = QUOTE_MESSAGES.author;

    it.each(['', ' ', '   ', '\t', '\n', ' \t\n '])('rejects %j as missing (IsNullOrWhiteSpace)', (value) => {
      expect(checkTrimmed(value, 5, messages)).toEqual(
        expect.objectContaining({ kind: 'required', message: 'Author is required.' }),
      );
    });

    it('accepts exactly max characters', () => {
      expect(checkTrimmed('abcde', 5, messages)).toBeUndefined();
    });

    it('rejects max + 1 characters with the API length message', () => {
      expect(checkTrimmed('abcdef', 5, messages)).toEqual(
        expect.objectContaining({
          kind: 'maxLength',
          maxLength: 5,
          message: 'Author must be between 1 and 200 characters.',
        }),
      );
    });

    it('does not count spaces at the start or end (the API trims first)', () => {
      expect(checkTrimmed('  abcde  ', 5, messages)).toBeUndefined();
    });

    it('counts spaces inside the value', () => {
      expect(checkTrimmed('ab de f', 5, messages)?.kind).toBe('maxLength');
    });
  });

  // The schema as Signal Forms runs it: proves the validate() rules really fire
  // on a form() built with the installed @angular/forms/signals.
  describe('quoteSchema on a real form()', () => {
    function makeForm(value: CreateQuoteRequest) {
      const model = signal(value);
      const f = form(model, quoteSchema, { injector: TestBed.inject(Injector) });
      return { model, f };
    }

    it('empty model: both fields invalid with the required messages', () => {
      const { f } = makeForm({ author: '', text: '' });
      expect(f().invalid()).toBe(true);
      expect(f.author().errors().map((e) => e.message)).toEqual(['Author is required.']);
      expect(f.text().errors().map((e) => e.message)).toEqual(['Quote text is required.']);
    });

    it('whitespace-only values are invalid (the built-in required() would accept them)', () => {
      const { f } = makeForm({ author: '   ', text: '\n\t ' });
      expect(f.author().errors()[0]?.kind).toBe('required');
      expect(f.text().errors()[0]?.kind).toBe('required');
    });

    it('201 / 1001 trimmed characters are invalid; 200 / 1000 with spaces around are valid', () => {
      const { model, f } = makeForm({ author: 'a'.repeat(201), text: 'b'.repeat(1001) });
      expect(f.author().errors()[0]?.message).toBe('Author must be between 1 and 200 characters.');
      expect(f.text().errors()[0]?.message).toBe('Quote text must be between 1 and 1000 characters.');

      model.set({ author: `  ${'a'.repeat(200)}  `, text: `  ${'b'.repeat(1000)}  ` });
      expect(f().valid()).toBe(true);
    });

    it('re-validates when the model changes (signals, no updateValueAndValidity)', () => {
      const { model, f } = makeForm({ author: '', text: 'x' });
      expect(f.author().invalid()).toBe(true);
      model.update((m) => ({ ...m, author: 'Seneca' }));
      expect(f.author().invalid()).toBe(false);
      expect(f().valid()).toBe(true);
    });
  });
});
