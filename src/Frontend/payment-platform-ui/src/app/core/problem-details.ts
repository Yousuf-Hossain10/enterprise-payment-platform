import { HttpErrorResponse } from '@angular/common/http';

const GENERIC = 'Something went wrong. Please try again.';

/**
 * Turns a failed HTTP call into a sentence a user can act on. The platform answers errors with RFC 7807
 * problem+json (docs/API-Guidelines.md), so the server's own `detail` is preferred; transport-level
 * failures and rate limiting, which have no useful body, get fixed wording.
 */
export function messageFromError(error: unknown, fallback: string = GENERIC): string {
  if (!(error instanceof HttpErrorResponse)) {
    return fallback;
  }

  if (error.status === 0) {
    return 'Cannot reach the server. Check your connection and try again.';
  }
  if (error.status === 429) {
    return 'Too many attempts. Please wait a minute and try again.';
  }
  if (error.status === 502 || error.status === 503 || error.status === 504) {
    return 'The service is temporarily unavailable. Please try again shortly.';
  }

  const body: unknown = error.error;
  if (body && typeof body === 'object') {
    const problem = body as { detail?: unknown; title?: unknown; errors?: unknown };

    // ValidationProblemDetails: { errors: { field: ["message", ...] } } - show the first message.
    if (problem.errors && typeof problem.errors === 'object') {
      for (const messages of Object.values(problem.errors as Record<string, unknown>)) {
        if (Array.isArray(messages) && typeof messages[0] === 'string') {
          return messages[0];
        }
      }
    }
    if (typeof problem.detail === 'string' && problem.detail.length > 0) {
      return problem.detail;
    }
    if (typeof problem.title === 'string' && problem.title.length > 0) {
      return problem.title;
    }
  }

  return fallback;
}
