/** A fresh random identifier. Wrapped so tests can control it. */
export function newId(): string {
  return crypto.randomUUID();
}

/**
 * Idempotency keys for a form that moves money.
 *
 * Every financial write carries an Idempotency-Key, and the server treats two requests with the same key as
 * one. So the key must be stable across RETRIES of the same intent and different for a NEW intent:
 *
 * - If a submit fails in a way that leaves the outcome unknown (the network dropped, a timeout), the user will
 *   press the button again. That retry must reuse the key, so if the first request did reach the server the
 *   second is recognised as a replay instead of moving money twice.
 * - Once an attempt has a definite outcome (it succeeded, or the server said no), or the user changes what they
 *   are asking for, the next submit is a new intent and gets a new key - otherwise a corrected request would be
 *   "replayed" back as the old answer.
 *
 * `fingerprint` identifies the intent (e.g. account + amount + reference); a different fingerprint is a new one.
 */
export class AttemptKey {
  private key: string | null = null;
  private fingerprint: string | null = null;

  constructor(private readonly generate: () => string = newId) {}

  /** The key to send for this intent: the same one as last time if the intent is unchanged and unsettled. */
  forIntent(fingerprint: string): string {
    if (this.key === null || this.fingerprint !== fingerprint) {
      this.key = this.generate();
      this.fingerprint = fingerprint;
    }
    return this.key;
  }

  /** The attempt reached a definite outcome; the next submit is a new intent. */
  settle(): void {
    this.key = null;
    this.fingerprint = null;
  }
}
