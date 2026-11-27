import { ComponentFixture, TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { AUTO_DISMISS_MS, NotificationService } from '../core/notifications/notification.service';
import { ToastContainer } from './toast-container';

describe('ToastContainer', () => {
  let fixture: ComponentFixture<ToastContainer>;
  let notifications: NotificationService;

  beforeEach(async () => {
    vi.useFakeTimers();
    await TestBed.configureTestingModule({ imports: [ToastContainer] }).compileComponents();
    notifications = TestBed.inject(NotificationService);
    fixture = TestBed.createComponent(ToastContainer);
    fixture.detectChanges();
  });

  afterEach(() => vi.useRealTimers());

  const el = () => fixture.nativeElement as HTMLElement;
  const render = () => fixture.detectChanges();

  it('has a polite status region and an assertive alert region from the start, even when empty', () => {
    expect(el().querySelector('[role="status"]')).not.toBeNull();
    expect(el().querySelector('[role="alert"]')).not.toBeNull();
    expect(el().querySelectorAll('.toast')).toHaveLength(0);
  });

  it('puts confirmations in the polite region and errors in the assertive one', () => {
    notifications.success('Funds added.');
    notifications.info('FYI.');
    notifications.error('Payment failed.');
    render();

    const polite = [...el().querySelectorAll('[role="status"] .message')].map((e) => e.textContent?.trim());
    const assertive = [...el().querySelectorAll('[role="alert"] .message')].map((e) => e.textContent?.trim());
    expect(polite).toEqual(['Funds added.', 'FYI.']);
    expect(assertive).toEqual(['Payment failed.']);
  });

  it('gives every dismiss button a label that says which message it dismisses', () => {
    notifications.error('Payment failed.');
    render();

    const button = el().querySelector<HTMLButtonElement>('.dismiss')!;
    expect(button.getAttribute('aria-label')).toBe('Dismiss: Payment failed.');
    expect(button.type).toBe('button');
  });

  it('dismisses a toast when its button is pressed', () => {
    notifications.error('Payment failed.');
    render();

    el().querySelector<HTMLButtonElement>('.dismiss')!.click();
    render();

    expect(el().querySelectorAll('.toast')).toHaveLength(0);
  });

  it('dismisses a toast when Escape is pressed inside it', () => {
    notifications.error('Payment failed.');
    render();

    el().querySelector('.toast')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    render();

    expect(el().querySelectorAll('.toast')).toHaveLength(0);
  });

  it('shows how many times a repeated message was raised', () => {
    notifications.error('Cannot reach the server.');
    notifications.error('Cannot reach the server.');
    render();

    expect(el().querySelectorAll('.toast')).toHaveLength(1);
    expect(el().querySelector('.count')?.textContent).toContain('×2');
  });

  it('keeps a toast on screen while it is hovered, and lets it go afterwards', () => {
    notifications.success('Funds added.');
    render();
    const toast = el().querySelector('.toast')!;

    toast.dispatchEvent(new MouseEvent('mouseenter'));
    vi.advanceTimersByTime(AUTO_DISMISS_MS * 3);
    render();
    expect(el().querySelectorAll('.toast')).toHaveLength(1);

    toast.dispatchEvent(new MouseEvent('mouseleave'));
    vi.advanceTimersByTime(AUTO_DISMISS_MS);
    render();
    expect(el().querySelectorAll('.toast')).toHaveLength(0);
  });

  it('keeps a toast on screen while focus is inside it', () => {
    notifications.success('Funds added.');
    render();
    const toast = el().querySelector('.toast')!;

    toast.dispatchEvent(new FocusEvent('focusin', { bubbles: true }));
    vi.advanceTimersByTime(AUTO_DISMISS_MS * 3);
    render();

    expect(el().querySelectorAll('.toast')).toHaveLength(1);
  });
});
