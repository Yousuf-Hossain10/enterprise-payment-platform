import { Injectable, signal } from '@angular/core';

export type ToastKind = 'success' | 'info' | 'error';

export interface Toast {
  readonly id: number;
  readonly kind: ToastKind;
  readonly message: string;
  /** How many times this same message has been raised while it was visible. */
  readonly count: number;
}

/** Success and info messages are confirmations; they clear themselves. */
export const AUTO_DISMISS_MS = 6000;
/** More than this at once is noise, and the oldest is long since read or ignored. */
export const MAX_VISIBLE_TOASTS = 4;

/**
 * App-wide transient messages ("toasts"), held as signals.
 *
 * Accessibility drives the rules here:
 * - An ERROR never times out. Someone has to be able to finish reading it (and decide what to do), and a
 *   message that vanishes on a timer is lost to anyone who reads slowly, uses a screen reader, or looked away.
 *   It stays until dismissed. Success/info messages are safe to clear themselves.
 * - A toast that is being read does not disappear under the reader: hovering or focusing it pauses its timer
 *   (see pause/resume) and leaving restarts it with the time that was left.
 * - Raising the same message again while it is showing does not stack duplicates (a failing request retried five
 *   times would otherwise bury the page); it bumps a counter and restarts the clock instead.
 *
 * Use toasts for TRANSIENT outcomes ("Funds added", "Couldn't refresh balances"). Results the user must act on,
 * or that belong beside a specific field or form, stay inline next to it.
 */
@Injectable({ providedIn: 'root' })
export class NotificationService {
  private readonly toastsState = signal<Toast[]>([]);
  readonly toasts = this.toastsState.asReadonly();

  private nextId = 1;
  private readonly timers = new Map<number, ReturnType<typeof setTimeout>>();
  private readonly timing = new Map<number, { startedAt: number; remainingMs: number }>();

  success(message: string): void {
    this.show('success', message);
  }

  info(message: string): void {
    this.show('info', message);
  }

  error(message: string): void {
    this.show('error', message);
  }

  show(kind: ToastKind, message: string): void {
    const existing = this.toastsState().find((t) => t.kind === kind && t.message === message);
    if (existing) {
      this.toastsState.update((all) => all.map((t) => (t.id === existing.id ? { ...t, count: t.count + 1 } : t)));
      this.schedule(existing.id, AUTO_DISMISS_MS, kind);
      return;
    }

    const toast: Toast = { id: this.nextId++, kind, message, count: 1 };
    this.toastsState.update((all) => {
      const next = [...all, toast];
      // Drop the oldest beyond the cap (cancelling their timers).
      while (next.length > MAX_VISIBLE_TOASTS) {
        this.cancel(next.shift()!.id);
      }
      return next;
    });
    this.schedule(toast.id, AUTO_DISMISS_MS, kind);
  }

  dismiss(id: number): void {
    this.cancel(id);
    this.toastsState.update((all) => all.filter((t) => t.id !== id));
  }

  clear(): void {
    for (const toast of this.toastsState()) {
      this.cancel(toast.id);
    }
    this.toastsState.set([]);
  }

  /** The reader is looking at this toast (hover/focus): stop its clock, remembering how much was left. */
  pause(id: number): void {
    const timing = this.timing.get(id);
    const timer = this.timers.get(id);
    if (!timing || timer === undefined) {
      return;
    }
    clearTimeout(timer);
    this.timers.delete(id);
    this.timing.set(id, { startedAt: 0, remainingMs: Math.max(timing.remainingMs - (Date.now() - timing.startedAt), 0) });
  }

  /** The reader looked away: restart the clock with the time that was left. */
  resume(id: number): void {
    const timing = this.timing.get(id);
    const toast = this.toastsState().find((t) => t.id === id);
    if (!timing || !toast || this.timers.has(id)) {
      return;
    }
    this.schedule(id, timing.remainingMs, toast.kind);
  }

  private schedule(id: number, durationMs: number, kind: ToastKind): void {
    this.cancel(id, /* keepTiming */ false);
    if (kind === 'error') {
      return; // errors persist until dismissed
    }
    this.timing.set(id, { startedAt: Date.now(), remainingMs: durationMs });
    this.timers.set(id, setTimeout(() => this.dismiss(id), durationMs));
  }

  private cancel(id: number, keepTiming = false): void {
    const timer = this.timers.get(id);
    if (timer !== undefined) {
      clearTimeout(timer);
      this.timers.delete(id);
    }
    if (!keepTiming) {
      this.timing.delete(id);
    }
  }
}
