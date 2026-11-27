import { HttpErrorResponse } from '@angular/common/http';
import { ErrorHandler } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { GlobalErrorHandler } from './global-error-handler';
import { NotificationService } from './notifications/notification.service';

describe('GlobalErrorHandler', () => {
  let handler: ErrorHandler;
  let notifications: NotificationService;

  beforeEach(() => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    TestBed.configureTestingModule({ providers: [{ provide: ErrorHandler, useClass: GlobalErrorHandler }] });
    handler = TestBed.inject(ErrorHandler);
    notifications = TestBed.inject(NotificationService);
  });

  afterEach(() => vi.restoreAllMocks());

  it('logs the error for developers', () => {
    const error = new Error('boom');

    handler.handleError(error);

    expect(console.error).toHaveBeenCalledWith(error);
  });

  it('shows the user a toast instead of failing silently, without leaking the technical message', () => {
    handler.handleError(new TypeError("Cannot read properties of undefined (reading 'x')"));

    const [toast] = notifications.toasts();
    expect(toast.kind).toBe('error');
    expect(toast.message).toMatch(/something went wrong/i);
    expect(toast.message).not.toContain('undefined');
  });

  it('explains an HTTP failure that nothing else handled in plain words', () => {
    handler.handleError(new HttpErrorResponse({ status: 0 }));

    expect(notifications.toasts()[0].message).toMatch(/cannot reach the server/i);
  });

  it('merges a burst of identical failures into one toast', () => {
    for (let i = 0; i < 5; i++) {
      handler.handleError(new Error('boom'));
    }

    expect(notifications.toasts()).toHaveLength(1);
    expect(notifications.toasts()[0].count).toBe(5);
  });

  it('never throws itself, even if the notification layer fails (that would recurse)', () => {
    vi.spyOn(notifications, 'error').mockImplementation(() => {
      throw new Error('toast layer down');
    });

    expect(() => handler.handleError(new Error('boom'))).not.toThrow();
    expect(console.error).toHaveBeenCalled();
  });
});
