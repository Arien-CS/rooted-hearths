import { TestBed } from '@angular/core/testing';

import {
  ActivatedRouteSnapshot,
  Router,
  RouterStateSnapshot,
  UrlTree,
  provideRouter
} from '@angular/router';

import { HttpErrorResponse } from '@angular/common/http';

import {
  Observable,
  firstValueFrom,
  of,
  throwError
} from 'rxjs';

import { vi } from 'vitest';

import { authGuard } from './auth.guard';
import { AuthService } from '../services/auth.service';

describe('authGuard', () => {
  const getSession = vi.fn();

  beforeEach(() => {
    getSession.mockReset();

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),

        {
          provide: AuthService,
          useValue: { getSession }
        }
      ]
    });
  });

  async function runGuard(): Promise<boolean | UrlTree> {
    const result = TestBed.runInInjectionContext(() =>
      authGuard(
        {} as ActivatedRouteSnapshot,
        {} as RouterStateSnapshot
      )
    ) as Observable<boolean | UrlTree>;

    return firstValueFrom(result);
  }

  it('should allow an authenticated user', async () => {
    getSession.mockReturnValue(
      of({ userId: 'test-user-id' })
    );

    expect(await runGuard()).toBe(true);
  });

  it('should redirect an unauthenticated user', async () => {
    getSession.mockReturnValue(
      throwError(() => new HttpErrorResponse({
        status: 401
      }))
    );

    const result = await runGuard();

    expect(result instanceof UrlTree).toBe(true);

    const router = TestBed.inject(Router);

    expect(router.serializeUrl(result as UrlTree))
      .toBe('/login');
  });
});