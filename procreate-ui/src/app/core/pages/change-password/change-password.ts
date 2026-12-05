import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import {
  AbstractControl,
  FormBuilder,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { Router } from '@angular/router';
import { AuthService } from '../../services/auth';
import { ToastService } from '../../services/toast';
import { IconComponent } from '../../components/icon/icon';

/** The confirmation has to agree with the new password. */
function passwordsMatch(group: AbstractControl): ValidationErrors | null {
  const next = group.get('newPassword')?.value;
  const confirm = group.get('confirmPassword')?.value;
  return !confirm || next === confirm ? null : { mismatch: true };
}

/**
 * A "change" that keeps the same password would clear the temporary-password
 * flag while the account stayed on a password somebody else chose and wrote
 * down. The API refuses it too; this only saves the round trip.
 */
function passwordIsNew(group: AbstractControl): ValidationErrors | null {
  const current = group.get('currentPassword')?.value;
  const next = group.get('newPassword')?.value;
  return !current || !next || current !== next ? null : { unchanged: true };
}

/**
 * Choosing your own password. One form for staff and for patients, because
 * the rules are the same and only the route behind it differs.
 *
 * It is reached two ways. From the account menu, by somebody who simply wants
 * a new password; and from the guard, which sends an account still holding
 * the temporary password an administrator issued. In the second case there is
 * nowhere else to go until it is done, so the page says why and offers no way
 * onwards but signing out.
 */
// Standalone, because both the console and the patient portal route to it
// and neither should have to pull in the other's module to do so.
@Component({
  selector: 'app-change-password',
  standalone: true,
  imports: [CommonModule, ReactiveFormsModule, IconComponent],
  templateUrl: './change-password.html',
  styleUrls: ['./change-password.scss'],
})
export class ChangePasswordComponent implements OnInit {
  form!: FormGroup;
  isSaving = false;
  errorMessage = '';

  /** True when an administrator's temporary password is what sent them here. */
  forced = false;
  isPatient = false;

  showCurrent = false;
  showNew = false;
  showConfirm = false;

  /** Mirrors PasswordPolicy.MinimumLength in the API. */
  readonly minimumLength = 8;

  readonly year = new Date().getFullYear();

  constructor(
    private fb: FormBuilder,
    private auth: AuthService,
    private router: Router,
    private toast: ToastService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    // Read once, on the way in: the flag is cleared the moment the change
    // lands, and the page should not change its mind about why it is open.
    this.forced = this.auth.mustChangePassword;
    this.isPatient = this.auth.isPatient;

    this.form = this.fb.group(
      {
        currentPassword: ['', [Validators.required]],
        newPassword: ['', [Validators.required, Validators.minLength(this.minimumLength)]],
        confirmPassword: ['', [Validators.required]],
      },
      { validators: [passwordsMatch, passwordIsNew] }
    );
  }

  get currentControl() { return this.form.get('currentPassword'); }
  get newControl() { return this.form.get('newPassword'); }
  get confirmControl() { return this.form.get('confirmPassword'); }

  /** Shown once the confirmation has been touched, not while it is half typed. */
  get mismatch(): boolean {
    return this.form.hasError('mismatch') && (this.confirmControl?.touched ?? false);
  }

  get unchanged(): boolean {
    return this.form.hasError('unchanged') && (this.newControl?.touched ?? false);
  }

  onSubmit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.isSaving = true;
    this.errorMessage = '';

    const { currentPassword, newPassword, confirmPassword } = this.form.value;
    this.auth.changePassword(currentPassword, newPassword, confirmPassword).subscribe({
      next: () => {
        this.toast.success('Your password has been changed.');
        // The flag is down by now, so this lands on the dashboard, the orders
        // desk or the portal rather than back here.
        this.router.navigate([this.auth.landingRoute]);
        this.cdr.markForCheck();
      },
      error: (err) => {
        this.isSaving = false;
        this.errorMessage =
          err?.error?.message ?? 'Your password could not be changed. Please try again.';
        this.cdr.markForCheck();
      },
    });
  }

  /** The only way off this page while a temporary password is in force. */
  signOut(): void {
    this.auth.logout();
  }

  cancel(): void {
    this.router.navigate([this.auth.landingRoute]);
  }
}
