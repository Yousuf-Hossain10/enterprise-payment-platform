import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { AUTO_DISMISS_MS, MAX_VISIBLE_TOASTS, NotificationService } from './notification.service';

describe('NotificationService', () => {
  let service: NotificationService;

  beforeEach(() => {
    vi.useFakeTimers();
    service = TestBed.inject(NotificationService);
  });

  afterEach(() => vi.useRealTimers());

  const messages = () => service.toasts().map((t) => `${t.kind}: ${t.message}`);

  it('shows a toast of each kind', () => {
    service.success('saved');
    service.info('fyi');
    service.error('failed');

    expect(messages()).toEqual(['success: saved', 'info: fyi', 'error: failed']);
  });

  it('clears confirmations by itself after the timeout', () => {
    service.success('saved');
    service.info('fyi');

    vi.advanceTimersByTime(AUTO_DISMISS_MS - 1);
    expect(service.toasts()).toHaveLength(2);
    vi.advanceTimersByTime(1);

    expect(service.toasts()).toHaveLength(0);
  });

  it('NEVER times out an error: someone must be able to finish reading it', () => {
    service.error('payment failed');

    vi.advanceTimersByTime(AUTO_DISMISS_MS * 100);

    expect(messages()).toEqual(['error: payment failed']);
  });

  it('dismisses a toast on request, and its timer does not later remove something else', () => {
    service.success('first');
    const id = service.toasts()[0].id;
    service.dismiss(id);
    service.success('second');

    vi.advanceTimersByTime(AUTO_DISMISS_MS - 1);

    expect(messages()).toEqual(['success: second']);
  });

  describe('repeated messages', () => {
    it('merges an identical message into one toast with a count instead of stacking duplicates', () => {
      service.error('Cannot reach the server.');
      service.error('Cannot reach the server.');
      service.error('Cannot reach the server.');

      expect(service.toasts()).toHaveLength(1);
      expect(service.toasts()[0].count).toBe(3);
    });

    it('does not merge the same text of a different kind, or different text of the same kind', () => {
      service.success('x');
      service.error('x');
      service.success('y');

      expect(service.toasts()).toHaveLength(3);
    });

    it('restarts the clock when a confirmation is raised again', () => {
      service.success('saved');
      vi.advanceTimersByTime(AUTO_DISMISS_MS - 1000);

      service.success('saved');
      vi.advanceTimersByTime(AUTO_DISMISS_MS - 1);

      expect(service.toasts()).toHaveLength(1);
      vi.advanceTimersByTime(1);
      expect(service.toasts()).toHaveLength(0);
    });

    it('lets a toast raised again after dismissal start fresh at count 1', () => {
      service.error('boom');
      service.dismiss(service.toasts()[0].id);

      service.error('boom');

      expect(service.toasts()[0].count).toBe(1);
    });
  });

  it(`never shows more than ${MAX_VISIBLE_TOASTS} at once, dropping the oldest`, () => {
    for (let i = 1; i <= MAX_VISIBLE_TOASTS + 2; i++) {
      service.info(`message ${i}`);
    }

    expect(service.toasts()).toHaveLength(MAX_VISIBLE_TOASTS);
    expect(service.toasts()[0].message).toBe('message 3');
    // The dropped toasts' timers are gone: nothing throws or resurrects them when time passes.
    vi.advanceTimersByTime(AUTO_DISMISS_MS * 2);
    expect(service.toasts()).toHaveLength(0);
  });

  describe('pausing while it is being read', () => {
    it('stops the clock on pause and resumes with the time that was left', () => {
      service.success('saved');
      const id = service.toasts()[0].id;

      vi.advanceTimersByTime(2000);
      service.pause(id);
      vi.advanceTimersByTime(AUTO_DISMISS_MS * 10);
      expect(service.toasts()).toHaveLength(1); // still there while paused

      service.resume(id);
      vi.advanceTimersByTime(AUTO_DISMISS_MS - 2000 - 1);
      expect(service.toasts()).toHaveLength(1);
      vi.advanceTimersByTime(1);
      expect(service.toasts()).toHaveLength(0);
    });

    it('ignores pause/resume for a toast that is gone, and double pauses/resumes', () => {
      service.success('saved');
      const id = service.toasts()[0].id;

      service.pause(id);
      service.pause(id);
      service.resume(id);
      service.resume(id);
      service.dismiss(id);

      expect(() => {
        service.pause(id);
        service.resume(id);
      }).not.toThrow();
      expect(service.toasts()).toHaveLength(0);
    });

    it('does not start a timer for an error on resume', () => {
      service.error('boom');
      const id = service.toasts()[0].id;

      service.pause(id);
      service.resume(id);
      vi.advanceTimersByTime(AUTO_DISMISS_MS * 10);

      expect(service.toasts()).toHaveLength(1);
    });
  });

  it('clear removes everything and cancels every timer', () => {
    service.success('a');
    service.error('b');

    service.clear();
    service.success('c');
    vi.advanceTimersByTime(AUTO_DISMISS_MS - 1);

    expect(messages()).toEqual(['success: c']);
  });
});
