import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';

import { NotificationService, Toast } from '../core/notifications/notification.service';

/**
 * Renders the app's toasts. Two regions, because assistive technology treats them differently:
 *  - `role="status"` (polite) for confirmations: announced when the user is idle, never interrupting them;
 *  - `role="alert"` (assertive) for errors: announced immediately, since the user needs to know now.
 * Both regions are always in the DOM (even when empty) - a live region added together with its content is
 * frequently not announced at all.
 *
 * A toast pauses its auto-dismiss while hovered or focused so it never disappears under someone reading it,
 * and can be dismissed with its button or by pressing Escape while focus is inside it.
 */
@Component({
  selector: 'app-toast-container',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './toast-container.html',
  styleUrl: './toast-container.scss',
})
export class ToastContainer {
  protected readonly notifications = inject(NotificationService);

  protected readonly polite = computed(() => this.notifications.toasts().filter((t) => t.kind !== 'error'));
  protected readonly assertive = computed(() => this.notifications.toasts().filter((t) => t.kind === 'error'));

  protected label(toast: Toast): string {
    return `Dismiss: ${toast.message}`;
  }
}
