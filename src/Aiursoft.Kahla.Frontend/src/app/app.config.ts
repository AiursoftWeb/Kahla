import { ApplicationConfig, provideZonelessChangeDetection } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { PreloadAllModules, provideRouter, withHashLocation, withPreloading } from '@angular/router';
import { routes } from './app.routes';
import { authUnauthorizedInterceptor } from './core/services/auth-interceptor';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZonelessChangeDetection(),
    provideHttpClient(withInterceptors([authUnauthorizedInterceptor])),
    provideRouter(routes, withHashLocation(), withPreloading(PreloadAllModules))
  ]
};
