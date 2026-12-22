import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';

import { AuthService, AuthUser } from './auth';
import { environment } from '../../../environments/environment';

/**
 * The service is where a session decides two things that matter here: which
 * endpoint a password change belongs to, and whether the account is still
 * being held on the temporary password an administrator issued. Both are read
 * from the stored session on every navigation, so both are asserted against
 * what is actually in local storage.
 */

class RouterStub {
  navigated: unknown[][] = [];
  navigate(commands: unknown[]) {
    this.navigated.push(commands);
    return Promise.resolve(true);
  }
}

function signIn(partial: Partial<AuthUser> = {}): void {
  const user: AuthUser = {
    id: 4,
    username: 'juan.delacruz',
    fullName: 'Juan Dela Cruz',
    role: 'Secretary',
    email: 'juan@example.test',
    ...partial,
  };
  localStorage.setItem('token', 'a.b.c');
  localStorage.setItem('user', JSON.stringify(user));
}

describe('AuthService', () => {
  let auth: AuthService;
  let http: HttpTestingController;

  function create(): void {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Router, useClass: RouterStub },
      ],
    });
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
  }

  beforeEach(() => {
    localStorage.clear();
    TestBed.resetTestingModule();
  });

  afterEach(() => {
    http?.verify();
    localStorage.clear();
  });

  // ----------------------------------------------------------
  // Still on a temporary password?
  // ----------------------------------------------------------

  it('reports no forced change for an account that chose its own password', () => {
    signIn();
    create();
    expect(auth.mustChangePassword).toBe(false);
  });

  it('reports a forced change while the temporary password stands', () => {
    signIn({ mustChangePassword: true });
    create();
    expect(auth.mustChangePassword).toBe(true);
  });

  it('sends a flagged account to the password page and nowhere else', () => {
    signIn({ mustChangePassword: true });
    create();
    expect(auth.nextRoute).toBe('/change-password');
  });

  it('sends everyone else to where they work', () => {
    signIn({ role: 'Secretary' });
    create();
    expect(auth.nextRoute).toBe('/app/dashboard');
  });

  // ----------------------------------------------------------
  // Which endpoint a change belongs to
  // ----------------------------------------------------------

  it('posts a staff change to the staff route', () => {
    signIn({ mustChangePassword: true });
    create();

    auth.changePassword('TempPass123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();

    const req = http.expectOne(`${environment.apiBase}/auth/change-password`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({
      currentPassword: 'TempPass123',
      newPassword: 'MyOwnPassword1',
      confirmPassword: 'MyOwnPassword1',
    });
    // Nothing identifies the account: the API reads it from the token.
    expect(Object.keys(req.request.body)).not.toContain('id');
    req.flush({ message: 'ok' });
  });

  it('posts a patient change to the portal route, against the patient record', () => {
    signIn({ role: 'Patient', patientCode: 'PT-20261015-0002' });
    create();

    auth.changePassword('OldOne12345', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();

    const req = http.expectOne(`${environment.apiBase}/auth/patient-change-password`);
    expect(req.request.method).toBe('POST');
    req.flush({ message: 'ok' });
  });

  // ----------------------------------------------------------
  // What a successful change does to the session in hand
  // ----------------------------------------------------------

  it('drops the forced-change flag once the change lands', () => {
    signIn({ mustChangePassword: true });
    create();

    auth.changePassword('TempPass123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();
    http.expectOne(`${environment.apiBase}/auth/change-password`).flush({ message: 'ok' });

    expect(auth.mustChangePassword).toBe(false);
    // Written through, not just held in memory: the guard reads this back
    // after a reload, and would otherwise shut them out all over again.
    expect(JSON.parse(localStorage.getItem('user')!).mustChangePassword).toBe(false);
  });

  it('takes the fresh token the change hands back', () => {
    signIn({ mustChangePassword: true });
    create();

    auth.changePassword('TempPass123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();
    http
      .expectOne(`${environment.apiBase}/auth/change-password`)
      .flush({ message: 'ok', token: 'fresh.token.value' });

    // The old token says the temporary password still stands, and the API
    // now refuses everything but this on such a token. Keeping it would
    // leave the session unable to go anywhere it has just earned.
    expect(auth.token).toBe('fresh.token.value');
  });

  it('keeps the token it has when the change hands back none', () => {
    signIn({ mustChangePassword: true });
    create();

    auth.changePassword('TempPass123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();
    http.expectOne(`${environment.apiBase}/auth/change-password`).flush({ message: 'ok' });

    expect(auth.token).toBe('a.b.c');
  });

  it('leaves the flag alone when the change is refused', () => {
    signIn({ mustChangePassword: true });
    create();

    auth.changePassword('WrongOne123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe({
      error: () => {},
    });
    http
      .expectOne(`${environment.apiBase}/auth/change-password`)
      .flush({ message: 'That is not your current password.' }, { status: 400, statusText: 'Bad Request' });

    expect(auth.mustChangePassword).toBe(true);
  });

  it('keeps the rest of the session intact when it clears the flag', () => {
    signIn({ mustChangePassword: true, role: 'Secretary' });
    create();

    auth.changePassword('TempPass123', 'MyOwnPassword1', 'MyOwnPassword1').subscribe();
    http.expectOne(`${environment.apiBase}/auth/change-password`).flush({ message: 'ok' });

    expect(auth.currentUser?.role).toBe('Secretary');
    expect(auth.currentUser?.fullName).toBe('Juan Dela Cruz');
    expect(auth.nextRoute).toBe('/app/dashboard');
  });
});
