import { HttpErrorResponse } from '@angular/common/http';

// The one error type the app sees for a failed HTTP call. errorInterceptor
// turns every HttpErrorResponse into an ApiError, so components and services
// never read raw status codes or response bodies.

export type ApiErrorKind =
  | 'network' // no response (status 0), or a 5xx with no body: the API is not reachable
  | 'validation' // 400 ValidationProblemDetails with field errors
  | 'bad-request' // 400 without field errors
  | 'unauthorized' // 401
  | 'forbidden' // 403
  | 'not-found' // 404
  | 'server' // 5xx with a ProblemDetails body from QuotesApi
  | 'unknown'; // any other status

// Field name (as the API sends it, e.g. "author", "text") -> its messages.
export type FieldErrors = Readonly<Record<string, readonly string[]>>;

// RFC 7807 ProblemDetails as QuotesApi sends it. Characterized for 400 in
// Day-15/CHARACTERIZATION-TEST-RESULTS.md:
//   { type, title, status, errors: { author: [...], text: [...] }, traceId }
// 500 (ExceptionMiddleware, read from the code, not characterized):
//   { title: "An unexpected error occurred.", status: 500, detail: "Please try again later." }
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  traceId?: string;
  errors?: FieldErrors;
}

export class ApiError extends Error {
  override readonly name = 'ApiError';

  constructor(
    readonly kind: ApiErrorKind,
    // HTTP status; 0 when the browser got no response at all.
    readonly status: number,
    // Friendly text, safe to show to the user. Never the raw response body.
    message: string,
    // Field-level validation messages, exactly as the API sent them.
    readonly fieldErrors: FieldErrors = {},
    // The parsed ProblemDetails body, if there was one (for logs/diagnostics).
    readonly problem: ProblemDetails | null = null,
  ) {
    super(message);
  }

  get hasFieldErrors(): boolean {
    return Object.keys(this.fieldErrors).length > 0;
  }
}

export const API_ERROR_MESSAGES: Record<ApiErrorKind, string> = {
  network: 'Cannot reach the Quotes API. Check your connection and that the API is running, then try again.',
  validation: 'Some values were not accepted by the Quotes API. Please check them and try again.',
  'bad-request': 'The request was not valid. Please check what you entered and try again.',
  unauthorized: 'You are not signed in, or your session has expired. Please sign in.',
  forbidden: 'You do not have permission to do this.',
  'not-found': 'The item you asked for was not found. It may have been deleted.',
  server: 'Something went wrong on the server. Please try again later.',
  unknown: 'Something went wrong. Please try again.',
};

export function toApiError(error: HttpErrorResponse): ApiError {
  const status = error.status;
  const problem = parseProblemDetails(error.error);

  // status 0: no response (API down, offline, CORS, aborted).
  // 5xx with no body: QuotesApi always sends ProblemDetails for its own 500s,
  // so an empty 5xx comes from something in front of it. The Angular dev-server
  // proxy answers exactly that (500, empty body) when QuotesApi is not running.
  if (status === 0 || (status >= 500 && problem === null)) {
    return new ApiError('network', status, API_ERROR_MESSAGES.network, {}, problem);
  }

  const kind = kindForStatus(status);
  if (kind === 'bad-request') {
    const fieldErrors = problem?.errors ?? {};
    if (Object.keys(fieldErrors).length > 0) {
      return new ApiError('validation', status, API_ERROR_MESSAGES.validation, fieldErrors, problem);
    }
  }
  return new ApiError(kind, status, API_ERROR_MESSAGES[kind], {}, problem);
}

function kindForStatus(status: number): ApiErrorKind {
  switch (status) {
    case 400:
      return 'bad-request';
    case 401:
      return 'unauthorized';
    case 403:
      return 'forbidden';
    case 404:
      return 'not-found';
    default:
      return status >= 500 ? 'server' : 'unknown';
  }
}

// Accepts only an object that looks like ProblemDetails. The 401/403 and 404
// responses of QuotesApi have no body, so they give null here.
function parseProblemDetails(body: unknown): ProblemDetails | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) {
    return null;
  }
  const b = body as Record<string, unknown>;
  if (!('title' in b) && !('status' in b) && !('errors' in b) && !('type' in b)) {
    return null;
  }
  return {
    type: asString(b['type']),
    title: asString(b['title']),
    status: typeof b['status'] === 'number' ? b['status'] : undefined,
    detail: asString(b['detail']),
    traceId: asString(b['traceId']),
    errors: parseFieldErrors(b['errors']),
  };
}

// { author: ["Author is required."], text: [...] } -> kept as-is: same keys,
// same order, every string message. Anything that is not a string is dropped.
function parseFieldErrors(value: unknown): FieldErrors | undefined {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    return undefined;
  }
  const result: Record<string, readonly string[]> = {};
  for (const [field, messages] of Object.entries(value)) {
    const list = Array.isArray(messages) ? messages.filter((m) => typeof m === 'string') : [];
    if (list.length > 0) {
      result[field] = list;
    }
  }
  return result;
}

function asString(value: unknown): string | undefined {
  return typeof value === 'string' ? value : undefined;
}
