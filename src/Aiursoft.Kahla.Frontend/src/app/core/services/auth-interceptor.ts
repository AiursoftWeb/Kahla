import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { KahlaRealtimeService } from './kahla-realtime.service';

let redirectingToLogin = false;

/**
 * Stops background WebSocket reconnection storms and redirects cleanly to sign-in
 * whenever an authenticated /api/* call returns HTTP 401 Unauthorized.
 */
export const authUnauthorizedInterceptor: HttpInterceptorFn = (req, next) => {
  const realtime = inject(KahlaRealtimeService);

  return next(req).pipe(
    catchError((err: unknown) => {
      if (
        err instanceof HttpErrorResponse &&
        err.status === 401 &&
        req.url.startsWith('/api/') &&
        (typeof navigator === 'undefined' || navigator.onLine !== false)
      ) {
        realtime.stop();
        if (typeof window !== 'undefined' && !redirectingToLogin) {
          redirectingToLogin = true;
          const returnUrl = `/app${window.location.hash || '#/conversations'}`;
          window.location.assign(`/Account/Login?ReturnUrl=${encodeURIComponent(returnUrl)}`);
        }
      }
      return throwError(() => err);
    })
  );
};
