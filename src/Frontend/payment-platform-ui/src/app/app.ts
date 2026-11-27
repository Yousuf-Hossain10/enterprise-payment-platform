import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, inject, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, skip } from 'rxjs';

import { AuthService } from './core/auth/auth.service';
import { ToastContainer } from './shared/toast-container';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, ToastContainer],
  templateUrl: './app.html',
  styleUrl: './app.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  protected readonly auth = inject(AuthService);

  private readonly main = viewChild.required<ElementRef<HTMLElement>>('main');

  constructor() {
    // A single-page app never reloads, so after a route change keyboard and screen-reader users are
    // left where the previous page's link was. Moving focus to the content region re-orients them.
    // The first navigation is skipped: on initial load the browser's own focus handling applies.
    inject(Router)
      .events.pipe(
        filter((event) => event instanceof NavigationEnd),
        skip(1),
        takeUntilDestroyed(inject(DestroyRef)),
      )
      .subscribe(() => this.focusMain());
  }

  /** The skip link's target. A plain `href="#main"` would resolve against the app's <base href> and navigate. */
  protected skipToMain(event: Event): void {
    event.preventDefault();
    this.focusMain();
  }

  protected signOut(): void {
    this.auth.logout().subscribe();
  }

  private focusMain(): void {
    this.main().nativeElement.focus();
  }
}
