import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';

import { ChangePasswordComponent } from './change-password';
import { AuthService } from '../../services/auth';
import { ToastService } from '../../services/toast';

/**
 * The form is the last thing standing between an account and a password
 * somebody else chose for it, so what is worth asserting is what it refuses:
 * a password too short to be worth having, a confirmation that disagrees, and
 * the temporary one typed in again. The API refuses all three as well - this
 * only saves the round trip, and the two must not drift apart.
 */

class AuthStub {
  mustChangePassword = false;
  isPatient = false;
  landingRoute = '/app/dashboard';

  /** Every change actually sent, so a test can assert that none was. */
  sent: Array<[string, string, string]> = [];
  failWith: string | null = null;
  loggedOut = false;

  changePassword(current: string, next: string, confirm: string) {
    this.sent.push([current, next, confirm]);
    if (this.failWith !== null) {
      return throwError(() => ({ error: { message: this.failWith } }));
    }
    return of({ message: 'Your password has been changed.' });
  }

  logout() {
    this.loggedOut = true;
  }
}

class ToastStub {
  successes: string[] = [];
  errors: string[] = [];
  success(message: string) { this.successes.push(message); }
  error(message: string) { this.errors.push(message); }
}

class RouterStub {
  navigated: unknown[][] = [];
  navigate(commands: unknown[]) {
    this.navigated.push(commands);
    return Promise.resolve(true);
  }
}

describe('ChangePasswordComponent', () => {
  let auth: AuthStub;
  let toast: ToastStub;
  let router: RouterStub;

  /** Builds the component fresh, after whatever a test has set on the stubs. */
  function build(): ChangePasswordComponent {
    const component = TestBed.createComponent(ChangePasswordComponent).componentInstance;
    component.ngOnInit();
    return component;
  }

  function fill(
    component: ChangePasswordComponent,
    current: string,
    next: string,
    confirm = next
  ): void {
    component.form.setValue({
      currentPassword: current,
      newPassword: next,
      confirmPassword: confirm,
    });
  }

  beforeEach(async () => {
    auth = new AuthStub();
    toast = new ToastStub();
    router = new RouterStub();

    await TestBed.configureTestingModule({
      imports: [ChangePasswordComponent],
      providers: [
        { provide: AuthService, useValue: auth },
        { provide: ToastService, useValue: toast },
        { provide: Router, useValue: router },
      ],
    }).compileComponents();
  });

  // ----------------------------------------------------------
  // Why the page is open
  // ----------------------------------------------------------

  it('opens as an ordinary change when the account chose its own password', () => {
    const component = build();
    expect(component.forced).toBe(false);
  });

  it('opens as a forced change when the account is still on a temporary password', () => {
    auth.mustChangePassword = true;
    const component = build();
    expect(component.forced).toBe(true);
  });

  it('keeps saying it is forced after the change clears the flag', () => {
    auth.mustChangePassword = true;
    const component = build();

    // What the service does the moment the change lands.
    auth.mustChangePassword = false;

    expect(component.forced).toBe(true);
  });

  // ----------------------------------------------------------
  // What it refuses to send
  // ----------------------------------------------------------

  it('refuses a new password shorter than the minimum', () => {
    const component = build();
    fill(component, 'TempPass123', 'short1');

    component.onSubmit();

    expect(auth.sent).toEqual([]);
    expect(component.newControl?.hasError('minlength')).toBe(true);
  });

  it('refuses a confirmation that disagrees with the new password', () => {
    const component = build();
    fill(component, 'TempPass123', 'LongEnough1', 'LongEnough2');

    component.onSubmit();

    expect(auth.sent).toEqual([]);
    expect(component.mismatch).toBe(true);
  });

  it('refuses the current password typed in again as the new one', () => {
    const component = build();
    fill(component, 'TempPass123', 'TempPass123');

    component.onSubmit();

    expect(auth.sent).toEqual([]);
    expect(component.unchanged).toBe(true);
  });

  it('refuses an empty form without complaining about a mismatch', () => {
    const component = build();

    component.onSubmit();

    expect(auth.sent).toEqual([]);
    // Two blanks do match each other; the complaint should be that they are blank.
    expect(component.mismatch).toBe(false);
    expect(component.currentControl?.hasError('required')).toBe(true);
  });

  // ----------------------------------------------------------
  // What it sends, and what happens next
  // ----------------------------------------------------------

  it('sends all three fields and moves on when the change is accepted', () => {
    const component = build();
    fill(component, 'TempPass123', 'MyOwnPassword1');

    component.onSubmit();

    expect(auth.sent).toEqual([['TempPass123', 'MyOwnPassword1', 'MyOwnPassword1']]);
    expect(toast.successes).toEqual(['Your password has been changed.']);
    expect(router.navigated).toEqual([['/app/dashboard']]);
  });

  it('follows the session to wherever it belongs, not always the dashboard', () => {
    auth.landingRoute = '/app/cashier';
    const component = build();
    fill(component, 'TempPass123', 'MyOwnPassword1');

    component.onSubmit();

    expect(router.navigated).toEqual([['/app/cashier']]);
  });

  it('shows what the API objected to and stays put', () => {
    auth.failWith = 'That is not your current password.';
    const component = build();
    fill(component, 'WrongOne123', 'MyOwnPassword1');

    component.onSubmit();

    expect(component.errorMessage).toBe('That is not your current password.');
    expect(router.navigated).toEqual([]);
    // Still usable: they have to be able to try again.
    expect(component.isSaving).toBe(false);
  });

  it('says something useful when the failure carries no message', () => {
    const component = build();
    auth.changePassword = (() =>
      throwError(() => new Error('network'))) as unknown as AuthStub['changePassword'];
    fill(component, 'TempPass123', 'MyOwnPassword1');

    component.onSubmit();

    expect(component.errorMessage).toBe(
      'Your password could not be changed. Please try again.'
    );
  });

  // ----------------------------------------------------------
  // The way out
  // ----------------------------------------------------------

  it('offers signing out as the only way off a forced change', () => {
    auth.mustChangePassword = true;
    const component = build();

    component.signOut();

    expect(auth.loggedOut).toBe(true);
  });

  it('lets an ordinary change be abandoned', () => {
    const component = build();

    component.cancel();

    expect(auth.loggedOut).toBe(false);
    expect(router.navigated).toEqual([['/app/dashboard']]);
  });
});
