import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { BehaviorSubject, Observable, tap } from 'rxjs';
import { Router } from '@angular/router';
import { environment } from '../../../environments/environment';

/**
 * The built-in staff roles, matching the API's Roles class exactly.
 *
 * There is no cashier here any more: the role was folded into the secretary,
 * and the API normalises the old key on the way out, so a session never
 * arrives under it.
 */
export const ROLES = {
  admin: 'Admin',
  doctor: 'Doctor',
  secretary: 'Secretary',
  staff: 'Staff',
} as const;

/**
 * Roles that no longer exist, and the one each was folded into. Mirrors the
 * API's Roles.Normalise. The API already normalises what it hands out, so
 * this is only for a session stored in a browser before the merge.
 */
const RETIRED_ROLES: Readonly<Record<string, string>> = {
  SuperAdmin: ROLES.admin,
  Cashier: ROLES.secretary,
};

/** The role a stored key means today. Anything current is itself. */
export function normaliseRole(role: string): string {
  return RETIRED_ROLES[role] ?? role;
}

export interface AuthUser {
  id: number;
  username: string;
  fullName: string;
  role: string;
  email: string;
  /** Present on a patient session only. */
  patientCode?: string;
  /**
   * Sidebar features granted by a custom role. Null/absent means the built-in
   * role decides the nav.
   */
  features?: string[] | null;
  /**
   * True while the account is still on the temporary password an
   * administrator issued. Staff sessions only; it goes false the moment they
   * choose their own. Absent on a patient session, which never has one.
   */
  mustChangePassword?: boolean;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private base = environment.apiBase;
  private userSubject = new BehaviorSubject<AuthUser | null>(this.loadUser());
  user$ = this.userSubject.asObservable();

  constructor(private http: HttpClient, private router: Router) {}

  /**
   * The session kept in this browser since the last sign-in.
   *
   * The role is read through {@link RETIRED_ROLES} on the way out. A session
   * stored before a role was merged still names the old one, and its holder
   * would otherwise sit in front of the wrong console until they happened to
   * sign out — which nothing would prompt them to do, because nothing would
   * look broken enough to try.
   */
  private loadUser(): AuthUser | null {
    const u = localStorage.getItem('user');
    if (!u) return null;
    const user: AuthUser = JSON.parse(u);
    return { ...user, role: normaliseRole(user.role) };
  }

  get currentUser(): AuthUser | null { return this.userSubject.value; }
  get isLoggedIn(): boolean { return !!localStorage.getItem('token'); }
  get token(): string | null { return localStorage.getItem('token'); }

  login(username: string, password: string): Observable<any> {
    return this.http.post<any>(`${this.base}/auth/login`, { username, password }).pipe(
      tap(res => {
        localStorage.setItem('token', res.token);
        localStorage.setItem('user', JSON.stringify(res.user));
        this.userSubject.next(res.user);
      })
    );
  }

  /** Portal sign-in by email, mobile number or patient code. */
  patientLogin(identifier: string, password: string): Observable<any> {
    return this.http
      .post<any>(`${this.base}/auth/patient-login`, { username: identifier, password })
      .pipe(tap((res) => this.store(res)));
  }

  /**
   * Takes on a session minted elsewhere — single sign-on hands one over
   * already built, rather than posting credentials from here.
   */
  adopt(res: { token: string; user: AuthUser }): void {
    this.store(res);
  }

  private store(res: { token: string; user: AuthUser }): void {
    localStorage.setItem('token', res.token);
    localStorage.setItem('user', JSON.stringify(res.user));
    this.userSubject.next(res.user);
  }

  get isPatient(): boolean {
    return this.currentUser?.role === 'Patient';
  }

  /**
   * True while an administrator's temporary password is still in force. The
   * guard reads this on every navigation, so it has to be answered from the
   * stored session rather than by asking the API again.
   */
  get mustChangePassword(): boolean {
    return this.currentUser?.mustChangePassword === true;
  }

  /**
   * Where a session belongs once it is ready to work: patients on the portal,
   * staff on the dashboard. Answered in one place so sign-in, single sign-on
   * and the password change cannot each decide differently.
   *
   * The cashier used to open straight onto the orders desk. That role is the
   * secretary now, and the secretary has a whole console to start from, so
   * the desk is a tab they reach for rather than the first thing they see.
   */
  get landingRoute(): string {
    return this.isPatient ? '/portal' : '/app/dashboard';
  }

  /**
   * Where to send this session next. An account still on its temporary
   * password goes nowhere but the password page.
   */
  get nextRoute(): string {
    if (!this.mustChangePassword) return this.landingRoute;
    return this.isPatient ? '/portal/change-password' : '/change-password';
  }

  /**
   * Changes the signed-in account's own password. Nothing identifies the
   * account: the API reads it from the token, so there is no id here for
   * anyone to point at somebody else. A patient session goes to the portal's
   * own route, which checks the patient record instead of the staff one.
   */
  changePassword(
    currentPassword: string,
    newPassword: string,
    confirmPassword: string
  ): Observable<any> {
    const path = this.isPatient ? 'auth/patient-change-password' : 'auth/change-password';
    return this.http
      .post<any>(`${this.base}/${path}`, { currentPassword, newPassword, confirmPassword })
      .pipe(tap(res => this.settle(res)));
  }

  /**
   * Takes the session off its temporary password.
   *
   * The API hands back a fresh token, because the one in hand says the
   * temporary password still stands and the API now refuses everything but
   * this on such a token. Swapping it is what lets them walk on into the
   * console instead of being bounced to sign in again.
   */
  private settle(res: { token?: string } | null | undefined): void {
    if (res?.token) localStorage.setItem('token', res.token);
    this.clearMustChangePassword();
  }

  /**
   * Drops the temporary-password flag from the session in hand, so the guard
   * stops intercepting and the prompt stops following them around without
   * their having to sign in again.
   */
  private clearMustChangePassword(): void {
    const user = this.currentUser;
    if (!user?.mustChangePassword) return;
    const updated: AuthUser = { ...user, mustChangePassword: false };
    localStorage.setItem('user', JSON.stringify(updated));
    this.userSubject.next(updated);
  }

  /** The signed-in account's id, or null when nobody is signed in. */
  get userId(): number | null {
    return this.currentUser?.id ?? null;
  }

  get role(): string {
    return this.currentUser?.role ?? '';
  }

  is(role: string): boolean {
    return this.role === role;
  }

  /**
   * The only role that may delete a SOAP note - and the one role that may
   * not edit one. The API enforces both; these only decide which buttons are
   * drawn, so a screen never offers an action that would be refused.
   */
  get isAdministrator(): boolean {
    return this.is(ROLES.admin);
  }

  /** The only role that may edit a patient's personal information. */
  get isSecretary(): boolean {
    return this.is(ROLES.secretary);
  }

  get isDoctor(): boolean {
    return this.is(ROLES.doctor);
  }

  /** The lab bench and imaging. Reads the calendar and the shelves, writes to neither. */
  get isMedTech(): boolean {
    return this.is(ROLES.staff);
  }

  /**
   * Who may change what the clinic holds in stock. Med techs and the front
   * desk open Inventory to look things up — what is left, what expires when
   * — but a count is only ever corrected by the administrator, so the ledger
   * stays worth reading. The API refuses the rest; this only decides which
   * buttons are drawn.
   */
  get canEditInventory(): boolean {
    return this.isAdministrator;
  }

  /**
   * Who may run the calendar: book, move, re-time, change a status, archive.
   * A med tech sees the day but does not arrange it. Recording that a
   * procedure is under way is done from the Diagnostics board instead.
   */
  get canEditAppointments(): boolean {
    return !this.isMedTech;
  }

  logout() {
    // A patient belongs back on the portal sign-in, not the staff one.
    const target = this.isPatient ? '/portal/login' : '/login';
    localStorage.removeItem('token');
    localStorage.removeItem('user');
    this.userSubject.next(null);
    this.router.navigate([target]);
  }
}
