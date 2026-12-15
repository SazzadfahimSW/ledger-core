import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { Session } from './session';

export const authGuard: CanActivateFn = async () => {
  const session = inject(Session);
  const router = inject(Router);

  await session.restore();

  return session.signedIn() ? true : router.createUrlTree(['/sign-in']);
};