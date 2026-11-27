import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, ErrorHandler, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { TitleStrategy, provideRouter, withComponentInputBinding } from '@angular/router';

import { routes } from './app.routes';
import { AuthService } from './core/auth/auth.service';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AppTitleStrategy } from './core/app-title-strategy';
import { GlobalErrorHandler } from './core/global-error-handler';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([authInterceptor])),
    { provide: TitleStrategy, useClass: AppTitleStrategy },
    // Uncaught errors become a visible toast (and a console log) instead of a page that silently stops working.
    { provide: ErrorHandler, useClass: GlobalErrorHandler },
    // After a page reload the access token (memory only) is gone; trade the stored refresh token for a
    // new one before the first route renders, so a reload does not sign the user out. Never blocks on failure.
    provideAppInitializer(() => inject(AuthService).restoreSession()),
  ],
};
