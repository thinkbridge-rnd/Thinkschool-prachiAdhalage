export const DEFAULT_RETURN_URL = '/quotes';

// The returnUrl query parameter comes from the address bar, so anyone can
// put anything in it. Only an in-app path is followed: it must start with a
// single "/" (not "//host" or "/\host", which browsers treat as another
// site) and must not point back at /login. Anything else goes to /quotes.
export function safeReturnUrl(raw: string | null | undefined): string {
  if (!raw || !raw.startsWith('/') || raw.startsWith('//') || raw.startsWith('/\\')) {
    return DEFAULT_RETURN_URL;
  }
  if (/^\/login(?:[/?#]|$)/.test(raw)) {
    return DEFAULT_RETURN_URL;
  }
  return raw;
}
