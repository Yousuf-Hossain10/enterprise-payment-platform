import { Injectable, inject } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterStateSnapshot, TitleStrategy } from '@angular/router';

export const APP_NAME = 'Payment Platform';

/**
 * Gives every route a distinct document title ("Wallet - Payment Platform"). The title is the first
 * thing a screen reader announces on navigation and what browser history/tabs show, so a route that
 * forgets its `title` still gets a sensible one (the bare app name).
 */
@Injectable({ providedIn: 'root' })
export class AppTitleStrategy extends TitleStrategy {
  private readonly title = inject(Title);

  override updateTitle(snapshot: RouterStateSnapshot): void {
    const routeTitle = this.buildTitle(snapshot);
    this.title.setTitle(routeTitle ? `${routeTitle} - ${APP_NAME}` : APP_NAME);
  }
}
