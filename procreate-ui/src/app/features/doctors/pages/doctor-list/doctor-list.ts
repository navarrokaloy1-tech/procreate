import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { Subject, debounceTime, distinctUntilChanged } from 'rxjs';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';

interface DoctorRow {
  id: number;
  doctorCode: string;
  fullName: string;
  specialty: string;
  subSpecialty: string;
  affiliation: string;
  referralCount: number;
  email: string;
  contactNumber: string;
  prcLicenseNumber: string;
  consultationFee: number;
  isActive: boolean;
  hasLogin: boolean;
}

interface ScheduleRow {
  dayOfWeek: number;
  isAvailable: boolean;
  startTime: string;
  endTime: string;
}

/** One period a doctor is away, as the API reports it. */
interface DayOffRow {
  id: number;
  date: string;
  reason: string;
  /** True for the whole date; false for the window below. */
  isAllDay: boolean;
  /** Wall-clock "HH:mm" in clinic time. Blank when isAllDay. */
  startTime: string;
  endTime: string;
  /** "all day" or "9:00 AM - 11:30 AM", ready to show. */
  window: string;
}

interface DayOffDraft {
  date: string;
  reason: string;
  isAllDay: boolean;
  startTime: string;
  endTime: string;
}

/** An appointment already booked inside a period being blocked out. */
interface DayOffConflict {
  id: number;
  appointmentCode: string;
  scheduledAt: string;
  patientName: string;
  status: string;
}

interface DayOffSaved {
  dayOff: DayOffRow;
  conflicts: DayOffConflict[];
}

interface DoctorDetail {
  id: number;
  doctorCode: string;
  firstName: string;
  middleName: string;
  lastName: string;
  suffix: string;
  gender: string;
  specialty: string;
  subSpecialty: string;
  affiliation: string;
  email: string;
  contactNumber: string;
  prcLicenseNumber: string;
  prcLicenseExpiry: string | null;
  ptrNumber: string;
  s2LicenseNumber: string;
  tinNumber: string;
  consultationFee: number;
  followUpFee: number;
  specialistFee: number;
  bio: string;
  isActive: boolean;
  userId: number | null;
  hasSignature: boolean;
  referralCount: number;
  schedules: ScheduleRow[];
}

@Component({
  selector: 'app-doctor-list',
  standalone: false,
  templateUrl: './doctor-list.html',
  styleUrl: './doctor-list.scss',
})
export class DoctorListComponent implements OnInit {
  readonly dayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

  readonly specialtyOptions = [
    'Obstetrics and Gynecology', 'Internal Medicine', 'Pediatrics',
    'Family Medicine', 'Radiology', 'Pathology', 'Surgery', 'Cardiology',
  ];

  readonly genderOptions = ['Male', 'Female', 'Other'];

  private readonly allTabs = [
    { id: 'personal', label: 'Personal Info', icon: 'user' },
    { id: 'licenses', label: 'Licenses', icon: 'credit-card' },
    { id: 'practice', label: 'Practice', icon: 'briefcase' },
    { id: 'schedule', label: 'Schedule', icon: 'calendar' },
  ];

  /**
   * The tabs this doctor actually has.
   *
   * An outside doctor is a referrer, not somebody who practises here: the
   * clinic holds none of their licensing — PRC, PTR, S2, TIN — and has no
   * clinic hours to give them. Rebuilt whenever the affiliation changes
   * rather than computed in the template, which under zoneless CD would
   * hand *ngFor a fresh array on every pass.
   */
  tabs = this.allTabs;

  /** True while the doctor on the form is an outside referrer. */
  get isOutsideDoctor(): boolean {
    return this.form.affiliation === 'Outside';
  }

  /** Call after anything changes the affiliation. */
  applyAffiliation(): void {
    this.tabs = this.isOutsideDoctor
      ? this.allTabs.filter(t => t.id !== 'licenses' && t.id !== 'schedule')
      : this.allTabs;

    // Never leave the form sitting on a tab that has just gone.
    if (!this.tabs.some(t => t.id === this.activeTab)) {
      this.activeTab = this.tabs[0].id;
    }
  }

  // --- When this doctor is away ------------------------------------------

  /**
   * Periods blocked out for the doctor on the form, from today forward.
   *
   * A block is either the whole date - leave, a conference, which is what a
   * day off has always meant - or a window of one, the way an out-of-office
   * entry works in a mail calendar: a hospital round from nine to eleven
   * leaves the afternoon bookable. Several windows can sit on the same date
   * as long as they do not overlap.
   *
   * Saved as they are added rather than with the rest of the form: a block is
   * a fact about the diary, not a draft, and somebody entering leave should
   * not have to remember to press Save afterwards. It needs a saved doctor to
   * hang on, so the section only appears once there is one.
   */
  daysOff: DayOffRow[] = [];

  dayOffForm: DayOffDraft = { date: '', reason: '', isAllDay: true, startTime: '', endTime: '' };

  /** The block being edited, or null while the form is adding a new one. */
  editingDayOffId: number | null = null;

  dayOffError = '';
  isSavingDayOff = false;

  /**
   * Appointments already booked inside the period being saved. Shown rather
   * than acted on: an appointment is an arrangement with a patient, and
   * nothing here cancels or moves one. Confirming blocks the time anyway and
   * leaves them exactly where they are.
   */
  dayOffConflicts: DayOffConflict[] = [];

  private loadDaysOff(): void {
    if (!this.editingId) {
      this.daysOff = [];
      return;
    }

    this.api
      .get<{ data: DayOffRow[] }>(`doctors/${this.editingId}/days-off`)
      .subscribe({
        next: res => {
          this.daysOff = res.data ?? [];
          this.cdr.markForCheck();
        },
        error: () => {
          this.daysOff = [];
          this.cdr.markForCheck();
        },
      });
  }

  /** Clears the form back to a blank whole-day block. */
  resetDayOffForm(): void {
    this.dayOffForm = { date: '', reason: '', isAllDay: true, startTime: '', endTime: '' };
    this.editingDayOffId = null;
    this.dayOffConflicts = [];
    this.dayOffError = '';
  }

  /** Loads an existing block into the form to change it. */
  editDayOff(day: DayOffRow): void {
    this.editingDayOffId = day.id;
    this.dayOffForm = {
      date: (day.date ?? '').slice(0, 10),
      reason: day.reason ?? '',
      isAllDay: day.isAllDay,
      startTime: day.startTime ?? '',
      endTime: day.endTime ?? '',
    };
    this.dayOffConflicts = [];
    this.dayOffError = '';
  }

  /** Ticking All day puts the window away; unticking offers a default one. */
  onAllDayChange(): void {
    if (this.dayOffForm.isAllDay) {
      this.dayOffForm.startTime = '';
      this.dayOffForm.endTime = '';
    } else if (!this.dayOffForm.startTime && !this.dayOffForm.endTime) {
      this.dayOffForm.startTime = '09:00';
      this.dayOffForm.endTime = '12:00';
    }
    this.dayOffConflicts = [];
  }

  /** Whether the form holds enough to be saved. The API checks it again. */
  get canSaveDayOff(): boolean {
    const form = this.dayOffForm;
    if (!form.date) return false;
    if (form.isAllDay) return true;
    return !!form.startTime && !!form.endTime && form.endTime > form.startTime;
  }

  /** What is wrong with the window as typed, for the inline hint. */
  get dayOffWindowHint(): string {
    const form = this.dayOffForm;
    if (form.isAllDay) return '';
    if (!form.startTime || !form.endTime)
      return 'A start and end time are needed unless the block is all day.';
    if (form.endTime <= form.startTime)
      return 'The end time has to be later than the start time.';
    return '';
  }

  /**
   * Saves the block. Appointments already in the window come back as a
   * refusal the first time, so the desk sees them before deciding; the
   * second attempt carries force and keeps them where they are.
   */
  saveDayOff(force = false): void {
    if (!this.editingId || !this.canSaveDayOff) {
      this.dayOffError = this.dayOffWindowHint || 'Pick a date first.';
      return;
    }

    this.isSavingDayOff = true;
    this.dayOffError = '';

    const body = {
      date: this.dayOffForm.date,
      reason: this.dayOffForm.reason,
      isAllDay: this.dayOffForm.isAllDay,
      startTime: this.dayOffForm.isAllDay ? '' : this.dayOffForm.startTime,
      endTime: this.dayOffForm.isAllDay ? '' : this.dayOffForm.endTime,
    };

    const path = this.editingDayOffId
      ? `doctors/${this.editingId}/days-off/${this.editingDayOffId}?force=${force}`
      : `doctors/${this.editingId}/days-off?force=${force}`;

    const request$ = this.editingDayOffId
      ? this.api.put<DayOffSaved>(path, body)
      : this.api.post<DayOffSaved>(path, body);

    request$.subscribe({
      next: saved => {
        const row = saved.dayOff;
        this.daysOff = [...this.daysOff.filter(d => d.id !== row.id), row]
          .sort(DoctorListComponent.byWhen);
        this.resetDayOffForm();
        this.isSavingDayOff = false;
        this.cdr.markForCheck();
      },
      // The form keeps what was typed, so nothing has to be entered twice.
      error: err => {
        this.isSavingDayOff = false;
        this.dayOffConflicts = err?.error?.conflicts ?? [];
        this.dayOffError =
          err?.error?.message ?? 'That blocked period could not be saved.';
        this.cdr.markForCheck();
      },
    });
  }

  /** Blocks the time even though appointments sit in it. Nothing is cancelled. */
  confirmDayOffOverAppointments(): void {
    this.saveDayOff(true);
  }

  removeDayOff(dayOffId: number): void {
    if (!this.editingId) return;

    this.api
      .delete<void>(`doctors/${this.editingId}/days-off/${dayOffId}`)
      .subscribe({
        next: () => {
          this.daysOff = this.daysOff.filter(d => d.id !== dayOffId);
          if (this.editingDayOffId === dayOffId) this.resetDayOffForm();
          this.cdr.markForCheck();
        },
        error: () => {
          this.dayOffError = 'That blocked period could not be removed.';
          this.cdr.markForCheck();
        },
      });
  }

  /** By date, whole days first, then by start time. */
  private static byWhen(a: DayOffRow, b: DayOffRow): number {
    const date = a.date.localeCompare(b.date);
    if (date !== 0) return date;
    if (a.isAllDay !== b.isAllDay) return a.isAllDay ? -1 : 1;
    return (a.startTime ?? '').localeCompare(b.startTime ?? '');
  }

  doctors: DoctorRow[] = [];
  specialties: string[] = [];
  totalCount = 0;
  pageIndex = 0;
  pageSize = 15;
  readonly pageSizeOptions = [15, 25, 50];

  searchTerm = '';
  specialtyFilter = '';
  statusFilter = '';
  isLoading = false;
  errorMessage = '';

  // --- Modal ---
  isModalOpen = false;
  isSaving = false;
  modalError = '';
  activeTab = 'personal';
  editingId: number | null = null;

  form = this.emptyForm();
  schedule: ScheduleRow[] = [];

  // --- Signature ---
  /** Picked but not yet uploaded; upload needs a doctor id to exist. */
  signatureFile: File | null = null;
  /** A data URL while picking, or the served image when editing. */
  signaturePreview: string | null = null;
  signatureError = '';
  /** Removed on an existing doctor, so saving should delete the stored one. */
  private signatureCleared = false;

  private readonly maxSignatureBytes = 2 * 1024 * 1024;
  private readonly signatureTypes = ['image/png', 'image/jpeg', 'image/webp', 'image/gif'];

  private searchSubject = new Subject<string>();

  constructor(
    private api: ApiService,
    private cdr: ChangeDetectorRef,
    private confirm: ConfirmService
  ) {}

  ngOnInit(): void {
    this.searchSubject.pipe(debounceTime(300), distinctUntilChanged()).subscribe((term) => {
      this.searchTerm = term;
      this.pageIndex = 0;
      this.load();
    });

    this.loadSpecialties();
    this.load();
  }

  private emptyForm() {
    return {
      firstName: '', middleName: '', lastName: '', suffix: '', gender: '',
      specialty: '', subSpecialty: '', affiliation: 'In-House', email: '', contactNumber: '',
      prcLicenseNumber: '', prcLicenseExpiry: '', ptrNumber: '',
      s2LicenseNumber: '', tinNumber: '',
      consultationFee: 0, followUpFee: 0, specialistFee: 0,
      bio: '', isActive: true, userId: null as number | null,
    };
  }

  // ----------------------------------------------------------
  // Loading
  // ----------------------------------------------------------

  load(): void {
    this.isLoading = true;
    this.errorMessage = '';

    this.api
      .get<{ total: number; data: DoctorRow[] }>('doctors', {
        search: this.searchTerm,
        specialty: this.specialtyFilter,
        isActive: this.statusFilter === '' ? null : this.statusFilter === 'active',
        page: this.pageIndex + 1,
        pageSize: this.pageSize,
      })
      .subscribe({
        next: (res) => {
          this.doctors = res.data;
          this.totalCount = res.total;
          this.isLoading = false;
          this.cdr.markForCheck();
        },
        error: () => {
          this.errorMessage = 'Could not load doctors.';
          this.isLoading = false;
          this.cdr.markForCheck();
        },
      });
  }

  private loadSpecialties(): void {
    this.api.get<string[]>('doctors/specialties').subscribe({
      next: (res) => {
        this.specialties = res;
        this.cdr.markForCheck();
      },
      error: () => this.cdr.markForCheck(),
    });
  }

  onSearch(term: string): void {
    this.searchSubject.next(term);
  }

  onSpecialtyChange(value: string): void {
    this.specialtyFilter = value;
    this.pageIndex = 0;
    this.load();
  }

  onStatusChange(value: string): void {
    this.statusFilter = value;
    this.pageIndex = 0;
    this.load();
  }

  onPageSizeChange(size: string): void {
    this.pageSize = Number(size);
    this.pageIndex = 0;
    this.load();
  }

  onPageChange(page: number): void {
    this.pageIndex = page;
    this.load();
  }

  clearFilters(): void {
    this.searchTerm = '';
    this.specialtyFilter = '';
    this.statusFilter = '';
    this.pageIndex = 0;
    this.load();
  }

  // ----------------------------------------------------------
  // Modal
  // ----------------------------------------------------------

  openCreate(): void {
    this.editingId = null;
    this.form = this.emptyForm();
    this.schedule = this.defaultSchedule();
    this.activeTab = 'personal';
    this.applyAffiliation();
    this.daysOff = [];
    this.resetDayOffForm();
    this.modalError = '';
    this.resetSignature();
    this.isModalOpen = true;
  }

  // ----------------------------------------------------------
  // Signature
  // ----------------------------------------------------------

  private resetSignature(): void {
    this.signatureFile = null;
    this.signaturePreview = null;
    this.signatureError = '';
    this.signatureCleared = false;
  }

  /**
   * Shows the picked file straight away rather than after saving, so a wrong
   * scan is obvious before it is stamped on anything.
   */
  onSignaturePicked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';

    if (!file) return;

    if (!this.signatureTypes.includes(file.type)) {
      this.signatureError = 'The signature must be a PNG, JPEG, WebP or GIF image.';
      return;
    }
    if (file.size > this.maxSignatureBytes) {
      this.signatureError = 'The signature must be under 2 MB.';
      return;
    }

    this.signatureError = '';
    this.signatureFile = file;
    this.signatureCleared = false;

    const reader = new FileReader();
    reader.onload = () => {
      this.signaturePreview = reader.result as string;
      // Zoneless: a FileReader callback does not mark the view.
      this.cdr.markForCheck();
    };
    reader.readAsDataURL(file);
  }

  removeSignature(): void {
    this.signatureFile = null;
    this.signaturePreview = null;
    this.signatureError = '';
    // Only meaningful when editing: it tells save to delete what is stored.
    this.signatureCleared = true;
  }

  /** Uploads or clears the signature, then continues with `done`. */
  private persistSignature(doctorId: number, done: () => void): void {
    if (this.signatureFile) {
      const body = new FormData();
      body.append('file', this.signatureFile);

      this.api.post<unknown>(`doctors/${doctorId}/signature`, body).subscribe({
        next: () => done(),
        error: (err) => {
          // The doctor is saved either way, so say what did not stick rather
          // than implying the whole thing failed.
          this.isSaving = false;
          this.modalError =
            err?.error?.message ?? 'Doctor saved, but the signature could not be uploaded.';
          this.load();
          this.cdr.markForCheck();
        },
      });
      return;
    }

    if (this.signatureCleared && this.editingId) {
      this.api.delete<unknown>(`doctors/${doctorId}/signature`).subscribe({
        next: () => done(),
        error: () => done(),
      });
      return;
    }

    done();
  }

  openEdit(row: DoctorRow): void {
    this.api.get<DoctorDetail>(`doctors/${row.id}`).subscribe({
      next: (detail) => {
        this.editingId = detail.id;
        this.form = {
          firstName: detail.firstName,
          middleName: detail.middleName,
          lastName: detail.lastName,
          suffix: detail.suffix,
          gender: detail.gender,
          specialty: detail.specialty,
          subSpecialty: detail.subSpecialty,
          affiliation: detail.affiliation,
          email: detail.email,
          contactNumber: detail.contactNumber,
          prcLicenseNumber: detail.prcLicenseNumber,
          prcLicenseExpiry: detail.prcLicenseExpiry
            ? detail.prcLicenseExpiry.substring(0, 10)
            : '',
          ptrNumber: detail.ptrNumber,
          s2LicenseNumber: detail.s2LicenseNumber,
          tinNumber: detail.tinNumber,
          consultationFee: detail.consultationFee,
          followUpFee: detail.followUpFee,
          specialistFee: detail.specialistFee,
          bio: detail.bio,
          isActive: detail.isActive,
          userId: detail.userId,
        };
        this.resetSignature();
        if (detail.hasSignature) {
          // Cache-busted: after replacing one, the old image would otherwise
          // keep being served from the browser cache at the same URL.
          this.signaturePreview =
            this.api.url(`doctors/${detail.id}/signature`) + `?v=${Date.now()}`;
        }

        this.schedule = detail.schedules.length
          ? detail.schedules.map((s) => ({ ...s }))
          : this.defaultSchedule();
        this.activeTab = 'personal';
        this.applyAffiliation();
        this.resetDayOffForm();
        this.loadDaysOff();
        this.modalError = '';
        this.isModalOpen = true;
        this.cdr.markForCheck();
      },
      error: () => {
        this.errorMessage = 'Could not load that doctor.';
        this.cdr.markForCheck();
      },
    });
  }

  private defaultSchedule(): ScheduleRow[] {
    return Array.from({ length: 7 }, (_, day) => ({
      dayOfWeek: day,
      isAvailable: day >= 1 && day <= 5,
      startTime: '08:00',
      endTime: '17:00',
    }));
  }

  closeModal(): void {
    this.isModalOpen = false;
    this.modalError = '';
  }

  selectTab(id: string): void {
    this.activeTab = id;
  }

  save(): void {
    if (!this.form.firstName.trim() || !this.form.lastName.trim()) {
      this.modalError = 'First and last name are required.';
      this.activeTab = 'personal';
      return;
    }
    if (!this.form.specialty) {
      this.modalError = 'Specialty is required.';
      this.activeTab = 'practice';
      return;
    }

    this.isSaving = true;
    this.modalError = '';

    const payload = {
      ...this.form,
      prcLicenseExpiry: this.form.prcLicenseExpiry || null,
    };

    const request$ = this.editingId
      ? this.api.put<DoctorDetail>(`doctors/${this.editingId}`, payload)
      : this.api.post<DoctorDetail>('doctors', payload);

    request$.subscribe({
      next: (saved) => {
        // Schedule is a separate endpoint, so persist it once the doctor exists.
        this.api.put<DoctorDetail>(`doctors/${saved.id}/schedule`, this.schedule).subscribe({
          next: () => {
            // The signature is its own endpoint too, and a new doctor has no
            // id to upload against until this point.
            this.persistSignature(saved.id, () => {
              this.isSaving = false;
              this.isModalOpen = false;
              this.loadSpecialties();
              this.load();
              this.cdr.markForCheck();
            });
          },
          error: () => {
            this.isSaving = false;
            this.modalError = 'Doctor saved, but the schedule could not be updated.';
            this.load();
            this.cdr.markForCheck();
          },
        });
      },
      error: (err) => {
        this.modalError = err?.error?.message ?? 'Could not save the doctor.';
        this.isSaving = false;
        this.cdr.markForCheck();
      },
    });
  }

  async remove(row: DoctorRow): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Remove doctor',
      message: `Remove ${row.fullName}?`,
      detail: 'Doctors with appointment history are deactivated instead.',
      confirmLabel: 'Remove',
    });
    if (!confirmed) return;

    this.api.delete<void>(`doctors/${row.id}`).subscribe({
      next: () => {
        this.load();
        this.cdr.markForCheck();
      },
      error: () => {
        this.errorMessage = 'Could not remove that doctor.';
        this.cdr.markForCheck();
      },
    });
  }

  initials(fullName: string): string {
    return fullName
      .replace(/^Dr\.\s*/i, '')
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((part) => part[0])
      .join('')
      .toLowerCase();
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
    return Array.from({ length: this.totalPages }, (_, i) => i);
  }
}
