import { HttpErrorResponse } from '@angular/common/http';

import { messageFromError } from './problem-details';

const failure = (status: number, error: unknown = null) => new HttpErrorResponse({ status, error });

describe('messageFromError', () => {
  it('prefers the problem+json detail the server supplied', () => {
    expect(messageFromError(failure(401, { title: 'Login failed', detail: 'Invalid email or password.' }))).toBe(
      'Invalid email or password.',
    );
  });

  it('falls back to the problem title when there is no detail', () => {
    expect(messageFromError(failure(409, { title: 'Registration failed' }))).toBe('Registration failed');
  });

  it('shows the first message of a validation problem', () => {
    const body = { title: 'One or more validation errors occurred.', errors: { 'Idempotency-Key': ['The Idempotency-Key header is required.'] } };

    expect(messageFromError(failure(400, body))).toBe('The Idempotency-Key header is required.');
  });

  it('explains an unreachable server in plain words', () => {
    expect(messageFromError(failure(0))).toMatch(/cannot reach the server/i);
  });

  it('explains rate limiting, which has no useful body', () => {
    expect(messageFromError(failure(429))).toMatch(/too many attempts/i);
  });

  it.each([502, 503, 504])('explains a %i as a temporary outage', (status) => {
    expect(messageFromError(failure(status))).toMatch(/temporarily unavailable/i);
  });

  it('uses the caller\'s fallback when the body has nothing usable', () => {
    expect(messageFromError(failure(500, { unrelated: true }), 'Could not save.')).toBe('Could not save.');
    expect(messageFromError(failure(500, 'plain text'), 'Could not save.')).toBe('Could not save.');
  });

  it('uses the fallback for anything that is not an HTTP error', () => {
    expect(messageFromError(new Error('boom'), 'Could not save.')).toBe('Could not save.');
    expect(messageFromError(undefined)).toMatch(/something went wrong/i);
  });
});
