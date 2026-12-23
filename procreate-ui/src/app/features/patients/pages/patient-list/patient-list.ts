import { Component, OnInit, OnDestroy, ChangeDetectorRef } from '@angular/core';
import { Router } from '@angular/router';
import { Subject, Subscription } from 'rxjs';
import { debounceTime, distinctUntilChanged } from 'rxjs/operators';
import { ApiService } from '../../../../core/services/api';
import { AuthService } from '../../../../core/services/auth';
import { ConfirmService } from '../../../../core/services/confirm';
import * as QRCode from 'qrcode';

export interface Patient {
  id: number;
  patientCode: string;
  firstName: string;
  lastName: string;
  middleName: string;
  dateOfBirth: string;
  gender: string;
  contactNumber: string;
  email: string;
  address: string;
  bloodType: string;
  suffix?: string;
  civilStatus?: string;
  occupation?: string;
  nationality?: string;
  landline?: string;
  country?: string;
  region?: string;
  province?: string;
  city?: string;
  zipCode?: string;
  philHealthNumber?: string;
  seniorCitizenId?: string;
  pwdId?: string;
  hmoProvider?: string;
  hmoAccountNumber?: string;
  emergencyContactName?: string;
  emergencyContactRelationship?: string;
  emergencyContactNumber?: string;
  emergencyContactNotes?: string;
}

@Component({
  selector: 'app-patient-list',
  standalone: false,
  templateUrl: './patient-list.html',
  styleUrl: './patient-list.scss',
})
export class PatientListComponent implements OnInit, OnDestroy {
  patients: Patient[] = [];
  totalCount = 0;
  pageIndex = 0;
  pageSize = 10;
  searchTerm = '';
  genderFilter = '';
  isLoading = false;

  /** Registration/edit sheet state; null id means a new patient. */
  isFormOpen = false;
  formPatientId: number | null = null;

  // --- The code patients scan to register themselves ---------------------

  isSignupQrOpen = false;
  /** The public sign-up page, as an address a phone camera can open. */
  signupUrl = '';
  signupQrDataUrl = '';
  signupQrError = '';

  readonly pageSizeOptions = [5, 10, 15, 20];

  private searchSubject = new Subject<string>();
  private subscriptions = new Subscription();

  constructor(
    private apiService: ApiService,
    private auth: AuthService,
    private router: Router,
    private cdr: ChangeDetectorRef,
    private confirm: ConfirmService
  ) {}

  /**
   * Whether this account may edit a patient's personal information.
   * Secretaries only - see the same rule on the patient chart. Viewing,
   * registering and everything else on this screen are unchanged.
   */
  get canEditPersonalInfo(): boolean {
    return this.auth.isSecretary;
  }

  ngOnInit(): void {
    const searchSub = this.searchSubject
      .pipe(debounceTime(300), distinctUntilChanged())
      .subscribe((term) => {
        this.searchTerm = term;
        this.pageIndex = 0;
        this.loadPatients();
        this.cdr.markForCheck();
      });

    this.subscriptions.add(searchSub);
    this.loadPatients();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  loadPatients(): void {
    this.isLoading = true;
    this.apiService
      .get<{ data: Patient[]; total: number }>('patients', {
        search: this.searchTerm,
        gender: this.genderFilter,
        page: this.pageIndex + 1,
        pageSize: this.pageSize,
      })
      .subscribe({
        next: (response) => {
          this.patients = response.data;
          this.totalCount = response.total;
          this.isLoading = false;
          this.cdr.markForCheck();
        },
        error: () => {
          this.isLoading = false;
          this.cdr.markForCheck();
        },
      });
  }

  onSearch(term: string): void {
    this.searchSubject.next(term);
  }

  onGenderChange(gender: string): void {
    this.genderFilter = gender;
    this.pageIndex = 0;
    this.loadPatients();
  }

  onPageSizeChange(size: string): void {
    this.pageSize = Number(size);
    this.pageIndex = 0;
    this.loadPatients();
  }

  clearFilters(): void {
    this.genderFilter = '';
    this.searchTerm = '';
    this.pageIndex = 0;
    this.loadPatients();
  }

  onPageChange(page: number): void {
    this.pageIndex = page;
    this.loadPatients();
  }

  async deletePatient(id: number): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Delete patient',
      message: 'Are you sure you want to delete this patient?',
      detail: 'This action cannot be undone.',
      confirmLabel: 'Delete',
    });
    if (!confirmed) return;

    this.apiService.delete<void>('patients/' + id).subscribe({
      next: () => {
        this.loadPatients();
        this.cdr.markForCheck();
      },
      error: () => {
        window.alert('Failed to delete patient. Please try again.');
        this.cdr.markForCheck();
      },
    });
  }

  viewPatient(id: number): void {
    this.router.navigate(['/app/patients', id]);
  }

  editPatient(id: number): void {
    if (!this.canEditPersonalInfo) return;
    this.formPatientId = id;
    this.isFormOpen = true;
  }

  // ----------------------------------------------------------
  // The code patients scan to register themselves
  // ----------------------------------------------------------

  /**
   * Shows the sign-up page as a QR code, to be printed and put up at the desk.
   *
   * The page it points at has been there all along; what was missing was a way
   * for a patient to reach it without being told an address to type. A code on
   * the counter is how somebody waiting fills their own details in, on their
   * own phone, instead of reading them across a desk to a clerk typing.
   *
   * Built from the address the console is being used at, so it is right on the
   * clinic's own domain and right again on a laptop testing against localhost,
   * with nothing to configure and nothing to go stale.
   */
  openSignupQr(): void {
    this.signupUrl = `${window.location.origin}/register`;
    this.signupQrError = '';
    this.signupQrDataUrl = '';
    this.isSignupQrOpen = true;

    QRCode.toDataURL(this.signupUrl, { errorCorrectionLevel: 'M', margin: 1, width: 320 })
      .then((url) => {
        this.signupQrDataUrl = url;
        this.cdr.markForCheck();
      })
      .catch(() => {
        // The address below the code is the fallback: it can still be typed,
        // or read out, so the desk is not stuck if drawing the code fails.
        this.signupQrError = 'The code could not be drawn. The address below still works.';
        this.cdr.markForCheck();
      });
  }

  closeSignupQr(): void {
    this.isSignupQrOpen = false;
  }

  /**
   * Prints the code on its own. Follows the slip-printing convention the
   * console already uses: body.printing-slip hides the page and the global
   * stylesheet reveals the one artefact marked .print-reveal, so what comes
   * out is a sheet for the counter rather than a screenshot of the patient
   * list behind it.
   */
  printSignupQr(): void {
    document.body.classList.add('printing-slip');

    const cleanup = () => {
      document.body.classList.remove('printing-slip');
      window.removeEventListener('afterprint', cleanup);
    };

    window.addEventListener('afterprint', cleanup);
    window.print();
  }

  newPatient(): void {
    this.formPatientId = null;
    this.isFormOpen = true;
  }

  onFormSaved(): void {
    this.isFormOpen = false;
    this.loadPatients();
  }

  onFormCancelled(): void {
    this.isFormOpen = false;
  }

  getPatientFullName(p: Patient): string {
    const parts = [p.firstName, p.middleName, p.lastName].filter(
      (part) => part && part.trim()
    );
    return parts.join(' ');
  }

  /** Two-letter monogram for the row avatar. */
  getInitials(p: Patient): string {
    return [p.firstName, p.lastName]
      .filter((part) => part && part.trim())
      .slice(0, 2)
      .map((part) => part.trim()[0])
      .join('')
      .toUpperCase();
  }

  /** Whole years elapsed since date of birth, or null when unknown. */
  getAge(dateOfBirth: string): number | null {
    if (!dateOfBirth) return null;

    const dob = new Date(dateOfBirth);
    if (isNaN(dob.getTime())) return null;

    const today = new Date();
    let age = today.getFullYear() - dob.getFullYear();
    const monthDelta = today.getMonth() - dob.getMonth();
    if (monthDelta < 0 || (monthDelta === 0 && today.getDate() < dob.getDate())) {
      age--;
    }
    return age >= 0 ? age : null;
  }

  get rangeStart(): number {
    return this.totalCount === 0 ? 0 : this.pageIndex * this.pageSize + 1;
  }

  get rangeEnd(): number {
    return Math.min((this.pageIndex + 1) * this.pageSize, this.totalCount);
  }

  get totalPages(): number {
    return Math.ceil(this.totalCount / this.pageSize);
  }

  get pages(): number[] {
    const total = this.totalPages;
    if (total <= 7) {
      return Array.from({ length: total }, (_, i) => i);
    }

    const current = this.pageIndex;
    const pages: number[] = [];

    pages.push(0);
    if (current > 3) pages.push(-1); // ellipsis marker

    const start = Math.max(1, current - 1);
    const end = Math.min(total - 2, current + 1);
    for (let i = start; i <= end; i++) {
      pages.push(i);
    }

    if (current < total - 4) pages.push(-2); // ellipsis marker
    pages.push(total - 1);

    return pages;
  }
}
