import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';

import { AuthGuard } from './auth-guard';
import { PasswordChangeGuard } from './password-change-guard';
import { AuthService } from '../services/auth';

/**
 * Between them these two decide where an account that has not chosen its own
 * password may go: nowhere in the console, and nowhere but the password page.
 * The pair has to be read together, because the obvious mistake is to guard
 * the password page with AuthGuard and have it bounce off itself.
 */

class AuthStub {
  isLoggedIn = true;
  isPatient = false;
  mustChangePassword = false;
}

class RouterStub {
  navigated: unknown[][] = [];
  navigate(commands: unknown[]) {
    this.navigated.push(commands);
    return Promise.resolve(true);
  }
}

describe('AuthGuard and PasswordChangeGuard', () => {
  let auth: AuthStub;
  let router: RouterStub;

  beforeEach(() => {
    auth = new AuthStub();
    router = new RouterStub();

    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        { provide: AuthService, useValue: auth },
        { provide: Router, useValue: router },
      ],
    });
  });

  const authGuard = () => TestBed.inject(AuthGuard);
  const passwordGuard = () => TestBed.inject(PasswordChangeGuard);

  // ----------------------------------------------------------
  // The console
  // ----------------------------------------------------------

  it('lets a settled staff session into the console', () => {
    expect(authGuard().canActivate()).toBe(true);
    expect(router.navigated).toEqual([]);
  });

  it('turns a temporary-password session away from the console', () => {
    auth.mustChangePassword = true;

    expect(authGuard().canActivate()).toBe(false);
    expect(router.navigated).toEqual([['/change-password']]);
  });

  it('still turns a signed-out visitor towards sign-in, not the password page', () => {
    auth.isLoggedIn = false;

    expect(authGuard().canActivate()).toBe(false);
    expect(router.navigated).toEqual([['/login']]);
  });

  it('still keeps a patient session out of the console', () => {
    auth.isPatient = true;

    expect(authGuard().canActivate()).toBe(false);
    expect(router.navigated).toEqual([['/portal']]);
  });

  // ----------------------------------------------------------
  // The password page itself
  // ----------------------------------------------------------

  it('opens the password page to the very session the console turned away', () => {
    auth.mustChangePassword = true;

    expect(passwordGuard().canActivate()).toBe(true);
    expect(router.navigated).toEqual([]);
  });

  it('opens it to someone who simply wants a new password', () => {
    expect(passwordGuard().canActivate()).toBe(true);
  });

  it('refuses it to a visitor with no session', () => {
    auth.isLoggedIn = false;

    expect(passwordGuard().canActivate()).toBe(false);
    expect(router.navigated).toEqual([['/login']]);
  });

  it('sends a patient to the portal copy, which posts to their own route', () => {
    auth.isPatient = true;

    expect(passwordGuard().canActivate()).toBe(false);
    expect(router.navigated).toEqual([['/portal/change-password']]);
  });
});
