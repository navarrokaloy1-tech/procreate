import { Injectable } from '@angular/core';
import { CanActivate, Router } from '@angular/router';
import { AuthService } from '../services/auth';

/**
 * Guards the staff change-password page.
 *
 * Deliberately not AuthGuard: that one sends an account still on its
 * temporary password here, so reusing it would bounce the page off itself.
 * All this asks is that somebody is signed in and that they are staff — a
 * patient changes their portal password on the portal's own route, which
 * posts to a different endpoint.
 */
@Injectable({ providedIn: 'root' })
export class PasswordChangeGuard implements CanActivate {
  constructor(private auth: AuthService, private router: Router) {}

  canActivate(): boolean {
    if (this.auth.isLoggedIn && !this.auth.isPatient) return true;

    this.router.navigate([this.auth.isPatient ? '/portal/change-password' : '/login']);
    return false;
  }
}
