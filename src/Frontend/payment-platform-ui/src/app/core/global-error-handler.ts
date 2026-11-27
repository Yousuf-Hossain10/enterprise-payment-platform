import { ErrorHandler, Injectable, inject } from '@angular/core';

import { NotificationService } from './notifications/notification.service';
import { messageFromError } from './problem-details';

const UNEXPECTED = 'Something went wrong. If it keeps happening, reload the page.';

/**
 * Where every error nothing else caught ends up (Angular routes uncaught errors here, and
 * provideBrowserGlobalErrorListeners adds window errors and unhandled promise rejections). Without it such
 * an error reaches the console and the user sees nothing - the page just stops responding. Here it is logged
 * for developers and surfaced as a toast, so a failure is never silent.
 *
 * Handling an error must not itself throw (that would recurse into this handler), so the toast is best-effort.
 */
@Injectable()
export class GlobalErrorHandler implements ErrorHandler {
  private readonly notifications = inject(NotificationService);

  handleError(error: unknown): void {
    console.error(error);

    try {
      this.notifications.error(messageFromError(error, UNEXPECTED));
    } catch {
      // The notification layer itself failed; the console log above is all that is left.
    }
  }
}
