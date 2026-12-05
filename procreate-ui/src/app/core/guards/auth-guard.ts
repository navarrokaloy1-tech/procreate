import { Injectable } from '@angular/core';
import { CanActivate, Router } from '@angular/router';
import { AuthService } from '../services/auth';

@Injectable({ providedIn: 'root' })
export class AuthGuard implements CanActivate {
  constructor(private auth: AuthService, private router: Router) {}

  canActivate(): boolean {
    // A patient session must not reach the console: its token is rejected by
    // every staff endpoint, so the screens would load empty.
    if (!this.auth.isLoggedIn || this.auth.isPatient) {
      this.router.navigate([this.auth.isPatient ? '/portal' : '/login']);
      return false;
    }

    // Still on the temporary password an administrator issued. The console
    // stays shut until they have chosen one of their own, so the account is
    // not left on a password that was read out over the phone.
    if (this.auth.mustChangePassword) {
      this.router.navigate(['/change-password']);
      return false;
    }

    return true;
  }
}
