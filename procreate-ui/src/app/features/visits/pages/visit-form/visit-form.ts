import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, FormGroup, ReactiveFormsModule, FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { debounceTime, distinctUntilChanged } from 'rxjs/operators';
import { ApiService } from '../../../../core/services/api';
import { ToastService } from '../../../../core/services/toast';
import { IconComponent } from '../../../../core/components/icon/icon';
import { ScrollOnErrorDirective } from '../../../../core/directives/scroll-on-error.directive';
import { QrScannerComponent } from '../../../../core/components/qr-scanner/qr-scanner';

export interface TestItem {
  id: number;
  code?: string;
  name: string;
  price: number;
  categoryId: number;
  categoryName: string;
}

export interface TestCategory {
  id: number;
  name: string;
  tests: TestItem[];
}

/** A predefined, reusable set of tests that can be applied then adjusted. */
export interface TestPanelOption {
  id: number;
  code: string;
  name: string;
  description: string;
  testIds: number[];
  totalPrice: number;
}

export interface PatientOption {
  id: number;
  patientCode: string;
  firstName: string;
  lastName: string;
}

/** One patient in the batch, with the tests chosen for them. */
interface BatchEntry {
  patient: PatientOption;
  testIds: Set<number>;
  /** Panels the user explicitly applied, so overlapping panels don't light up. */
  appliedPanels: Set<number>;
}

/** A consultation the batch just created, as the API hands it back. */
interface RegisteredVisit {
  id: number;
  visitCode: string;
  patientId: number;
  totalAmount: number;
}

/** One thing a patient is being charged for, off the counter's own view. */
interface CheckoutLine {
  kind: 'test' | 'service';
  id: number;
  description: string;
  category: string;
  charged: number;
  paid: number;
  balance: number;
  settled: boolean;
}

/** A consultation as the counter sees it: what is owed, line by line. */
interface CheckoutVisit {
  id: number;
  visitCode: string;
  patientName: string;
  total: number;
  paid: number;
  balance: number;
  settled: boolean;
  lines: CheckoutLine[];
}

@Component({
  selector: 'app-visit-form',
  standalone: true,
  imports: [CommonModule, ReactiveFormsModule, FormsModule, IconComponent, QrScannerComponent, ScrollOnErrorDirective],
  templateUrl: './visit-form.html',
  styleUrl: './visit-form.scss',
})
export class VisitForm implements OnInit, OnDestroy {
  visitForm!: FormGroup;

  /** Registered-doctor suggestions for the Referring Physician field. */
  doctorResults: { id: number; fullName: string; specialty: string }[] = [];
  /** Set when a suggestion is picked, so the referral is attributed to a doctor. */
  referringDoctorId: number | null = null;
  private subscriptions = new Subscription();
  testCategories: TestCategory[] = [];
  panels: TestPanelOption[] = [];
  testSearch = '';
  patientOptions: PatientOption[] = [];
  patientSearch = '';
  isLoadingTests = true;
  isSaving = false;
  errorMessage = '';
  successMessage = '';
  private successTimer?: ReturnType<typeof setTimeout>;

  /**
   * Patients queued for registration. Each becomes its own consultation —
   * a visit belongs to one patient, so a group is several visits, not one
   * shared record.
   */
  entries: BatchEntry[] = [];
  /** Index of the entry whose tests are being edited. */
  activeIndex = 0;

  isScannerOpen = false;
  scanError = '';

  // ----------------------------------------------------------
  // Checkout — taking the money for what was just registered
  // ----------------------------------------------------------
  //
  // Registering and paying are one errand at the counter, and they used to be
  // two screens: the clerk ordered the tests here, then went to Service
  // Payments, found the patient again and ticked the same tests a second time
  // to say what was being paid for. Nothing was learned in between — the
  // lines being settled are the lines just ordered — so the second screen was
  // asking the clerk to repeat themselves while somebody stood at the desk.
  //
  // The payment step now opens where the order was placed, with the lines
  // already ticked. It is a step and not a requirement: a patient who will
  // pay on the way out is skipped, and Service Payments remains exactly as it
  // was for them, and for anyone paying off an older consultation.

  isCheckoutOpen = false;
  /** The consultations this batch created, served one at a time. */
  private checkoutQueue: RegisteredVisit[] = [];
  checkoutIndex = 0;

  checkoutVisit: CheckoutVisit | null = null;
  /** Which lines this payment is for, keyed "kind:id" so the two never clash. */
  checkoutPicked = new Set<string>();

  checkoutMethod = 'Cash';
  checkoutTendered: number | null = null;
  checkoutDiscount: number | null = null;

  isCheckoutLoading = false;
  isCheckoutSaving = false;
  checkoutError = '';
  /** Receipt numbers taken during this batch, shown as it is worked through. */
  checkoutReceipts: string[] = [];

  readonly paymentMethods = ['Cash', 'GCash', 'Card', 'Bank Transfer', 'HMO'];

  constructor(
    private fb: FormBuilder,
    private apiService: ApiService,
    private router: Router,
    private cdr: ChangeDetectorRef,
    private toast: ToastService
  ) {}

  ngOnInit(): void {
    this.visitForm = this.fb.group({
      referringPhysician: [''],
      purposeOfVisit: [''],
      notes: [''],
    });

    this.loadTests();
    this.loadPanels();

    // Suggest registered doctors as the referring physician is typed. Editing
    // the text drops any previously picked doctor so a typed-over name is not
    // silently attributed to the wrong one.
    const ref = this.visitForm.get('referringPhysician')!;
    this.subscriptions.add(
      ref.valueChanges.pipe(debounceTime(250), distinctUntilChanged()).subscribe((term: string) => {
        this.referringDoctorId = null;
        this.searchDoctors(term ?? '');
      }),
    );
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  private searchDoctors(term: string): void {
    if (!term.trim()) {
      this.doctorResults = [];
      this.cdr.markForCheck();
      return;
    }

    this.apiService
      .get<{ data: { id: number; fullName: string; specialty: string }[] }>('doctors', {
        search: term,
        isActive: true,
        pageSize: 6,
      })
      .subscribe({
        next: (res) => {
          this.doctorResults = res.data ?? [];
          this.cdr.markForCheck();
        },
        error: () => {
          this.doctorResults = [];
          this.cdr.markForCheck();
        },
      });
  }

  /** Picks a registered doctor: fills the name and attributes the referral. */
  chooseDoctor(doctor: { id: number; fullName: string }): void {
    this.referringDoctorId = doctor.id;
    // Suppress valueChanges so picking does not clear the id we just set.
    this.visitForm.get('referringPhysician')!.setValue(doctor.fullName, { emitEvent: false });
    this.doctorResults = [];
  }

  loadTests(): void {
    this.isLoadingTests = true;
    this.apiService.get<TestCategory[]>('lab/categories').subscribe({
      next: (categories) => {
        this.testCategories = categories;
        this.isLoadingTests = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.isLoadingTests = false;
        this.cdr.markForCheck();
      },
    });
  }

  loadPanels(): void {
    this.apiService.get<TestPanelOption[]>('lab/panels').subscribe({
      next: (panels) => {
        this.panels = panels;
        this.cdr.markForCheck();
      },
      error: () => this.cdr.markForCheck(),
    });
  }

  // ----------------------------------------------------------
  // Patient search / batch
  // ----------------------------------------------------------

  searchPatients(): void {
    if (!this.patientSearch.trim()) {
      this.patientOptions = [];
      return;
    }

    this.apiService
      .get<{ data: PatientOption[] }>('patients', {
        search: this.patientSearch,
        pageSize: 10,
      })
      .subscribe({
        next: (response) => {
          this.patientOptions = response.data;
          this.cdr.markForCheck();
        },
        error: () => {
          this.patientOptions = [];
          this.cdr.markForCheck();
        },
      });
  }

  addPatient(patient: PatientOption): boolean {
    if (this.entries.some((e) => e.patient.id === patient.id)) {
      this.errorMessage = `${patient.firstName} ${patient.lastName} is already in this batch.`;
      return false;
    }

    this.entries.push({ patient, testIds: new Set<number>(), appliedPanels: new Set<number>() });
    this.activeIndex = this.entries.length - 1;
    this.patientSearch = '';
    this.patientOptions = [];
    this.errorMessage = '';
    return true;
  }

  selectPatient(patient: PatientOption): void {
    this.addPatient(patient);
  }

  removeEntry(index: number): void {
    this.entries.splice(index, 1);
    if (this.activeIndex >= this.entries.length) {
      this.activeIndex = Math.max(0, this.entries.length - 1);
    }
  }

  setActive(index: number): void {
    this.activeIndex = index;
  }

  get activeEntry(): BatchEntry | null {
    return this.entries[this.activeIndex] ?? null;
  }

  // ----------------------------------------------------------
  // QR scanning
  // ----------------------------------------------------------

  openScanner(): void {
    this.scanError = '';
    this.isScannerOpen = true;
  }

  closeScanner(): void {
    this.isScannerOpen = false;
    this.scanError = '';
  }

  /** Resolves a scanned payload to a patient and adds them to the batch. */
  onScanned(code: string): void {
    this.scanError = '';

    this.apiService.get<PatientOption>(`patients/by-code/${encodeURIComponent(code)}`).subscribe({
      next: (patient) => {
        const added = this.addPatient(patient);
        if (added) {
          // Keep the scanner open so a queue can be scanned back to back.
          this.scanError = '';
        } else {
          this.scanError = `${patient.firstName} ${patient.lastName} is already in this batch.`;
        }
        this.cdr.markForCheck();
      },
      error: (err) => {
        this.scanError =
          err?.error?.message ?? `No patient matches "${code}".`;
        this.cdr.markForCheck();
      },
    });
  }

  // ----------------------------------------------------------
  // Test selection
  // ----------------------------------------------------------

  toggleTest(testId: number): void {
    const entry = this.activeEntry;
    if (!entry) return;

    if (entry.testIds.has(testId)) entry.testIds.delete(testId);
    else entry.testIds.add(testId);
  }

  isTestSelected(testId: number): boolean {
    return this.activeEntry?.testIds.has(testId) ?? false;
  }

  // ----------------------------------------------------------
  // Search + panels
  // ----------------------------------------------------------

  /** Tests in a category that match the current search box. */
  visibleTests(category: TestCategory): TestItem[] {
    const q = this.testSearch.trim().toLowerCase();
    if (!q) return category.tests;
    return category.tests.filter(
      (t) => t.name.toLowerCase().includes(q) || (t.code ?? '').toLowerCase().includes(q)
    );
  }

  /** Categories that still have at least one test matching the search. */
  get visibleCategories(): TestCategory[] {
    return this.testCategories.filter((c) => this.visibleTests(c).length > 0);
  }

  /**
   * Toggles a panel for the active patient. Applying adds its tests; clicking
   * again removes them — but keeps any test still needed by another panel the
   * user applied, since panels overlap. Tests stay individually editable.
   */
  applyPanel(panel: TestPanelOption): void {
    const entry = this.activeEntry;
    if (!entry) return;

    if (entry.appliedPanels.has(panel.id)) {
      const keep = new Set<number>();
      for (const other of this.panels)
        if (other.id !== panel.id && entry.appliedPanels.has(other.id))
          other.testIds.forEach((id) => keep.add(id));
      panel.testIds.forEach((id) => { if (!keep.has(id)) entry.testIds.delete(id); });
      entry.appliedPanels.delete(panel.id);
    } else {
      panel.testIds.forEach((id) => entry.testIds.add(id));
      entry.appliedPanels.add(panel.id);
    }
  }

  /** True only when the user explicitly applied this panel to the active patient. */
  isPanelApplied(panel: TestPanelOption): boolean {
    return this.activeEntry?.appliedPanels.has(panel.id) ?? false;
  }

  /** Copies the active patient's selection onto everyone else in the batch. */
  applyTestsToAll(): void {
    const entry = this.activeEntry;
    if (!entry || this.entries.length < 2) return;

    for (const other of this.entries) {
      if (other === entry) continue;
      other.testIds = new Set(entry.testIds);
      other.appliedPanels = new Set(entry.appliedPanels);
    }
  }

  private allTests(): TestItem[] {
    return this.testCategories.flatMap((c) => c.tests);
  }

  testsFor(entry: BatchEntry): TestItem[] {
    return this.allTests().filter((t) => entry.testIds.has(t.id));
  }

  get selectedTestItems(): TestItem[] {
    const entry = this.activeEntry;
    return entry ? this.testsFor(entry) : [];
  }

  entryTotal(entry: BatchEntry): number {
    return this.testsFor(entry).reduce((sum, t) => sum + t.price, 0);
  }

  get totalAmount(): number {
    const entry = this.activeEntry;
    return entry ? this.entryTotal(entry) : 0;
  }

  get batchTotal(): number {
    return this.entries.reduce((sum, e) => sum + this.entryTotal(e), 0);
  }

  get entriesWithoutTests(): number {
    return this.entries.filter((e) => e.testIds.size === 0).length;
  }

  // ----------------------------------------------------------
  // Save
  // ----------------------------------------------------------

  onSubmit(): void {
    if (this.entries.length === 0) {
      this.errorMessage = 'Add at least one patient.';
      return;
    }

    if (this.entriesWithoutTests > 0) {
      this.errorMessage =
        this.entriesWithoutTests === 1
          ? 'One patient has no tests selected.'
          : `${this.entriesWithoutTests} patients have no tests selected.`;
      return;
    }

    this.isSaving = true;
    this.errorMessage = '';

    const shared = this.visitForm.value;

    const payload = {
      referringPhysician: shared.referringPhysician ?? '',
      referringDoctorId: this.referringDoctorId,
      purposeOfVisit: shared.purposeOfVisit ?? '',
      entries: this.entries.map((e) => ({
        patientId: e.patient.id,
        testIds: Array.from(e.testIds),
        // Panels the clerk applied, so each test's panel is recorded on its order.
        appliedPanelIds: Array.from(e.appliedPanels),
      })),
    };

    // One request for the whole batch, so a group is registered atomically
    // rather than leaving half the queue created if something fails midway.
    const registered = this.entries.length;
    this.apiService
      .post<{ created: number; visits: RegisteredVisit[] }>('visits/batch', payload)
      .subscribe({
      next: (response) => {
        this.isSaving = false;
        // On the Cashier Desk the money is taken here, on the strength of the
        // order just placed — see the checkout block above. From New
        // Consultation nothing is owed at this desk, so it hands off to the
        // lab worklist as it always has.
        if (this.onCashier) {
          this.openCheckout(response?.visits ?? [], registered);
        } else {
          this.toast.success(
            `Lab order created for ${registered} ${registered === 1 ? 'patient' : 'patients'}.`
          );
          this.router.navigate(['/app/lab-results']);
        }
        this.cdr.markForCheck();
      },
      error: (err) => {
        this.errorMessage = err?.error?.message ?? 'Could not register the order.';
        this.isSaving = false;
        this.cdr.markForCheck();
      },
    });
  }

  // ----------------------------------------------------------
  // Checkout
  // ----------------------------------------------------------

  /**
   * Opens the payment step on the consultations just registered.
   *
   * If the batch came back without them — an older API, or a response that
   * lost its way — the desk falls back to what it did before: say what was
   * registered and clear for the next patient. The orders are saved either
   * way, and Service Payments can settle them; the checkout is the
   * convenience, not the record.
   */
  private openCheckout(visits: RegisteredVisit[], registered: number): void {
    if (visits.length === 0) {
      this.resetBatch();
      this.flashSuccess(
        `Registered ${registered} ${registered === 1 ? 'patient' : 'patients'}. Ready for the next.`
      );
      return;
    }

    this.checkoutQueue = visits;
    this.checkoutIndex = 0;
    this.checkoutReceipts = [];
    this.isCheckoutOpen = true;
    this.loadCheckoutVisit();
  }

  /** Fetches the consultation being settled, and ticks everything it owes. */
  private loadCheckoutVisit(): void {
    const visit = this.checkoutQueue[this.checkoutIndex];
    if (!visit) {
      this.finishCheckout();
      return;
    }

    this.isCheckoutLoading = true;
    this.checkoutError = '';
    this.checkoutVisit = null;
    this.resetCheckoutPayment();

    this.apiService.get<CheckoutVisit>(`cashier/visits/${visit.id}`).subscribe({
      next: (loaded) => {
        this.checkoutVisit = loaded;

        // Everything unpaid starts ticked. These are the tests the clerk
        // chose a moment ago, on this screen — asking them to choose the
        // same ones again is the step this whole thing exists to remove.
        // They can still be unticked, for a patient paying for part of it.
        this.checkoutPicked = new Set(
          (loaded.lines ?? []).filter((l) => !l.settled).map((l) => this.checkoutKey(l))
        );
        this.checkoutTendered = this.checkoutDue > 0 ? this.checkoutDue : null;

        this.isCheckoutLoading = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.checkoutError =
          'The consultation was registered, but its charges could not be loaded. ' +
          'It can be settled from Service Payments.';
        this.isCheckoutLoading = false;
        this.cdr.markForCheck();
      },
    });
  }

  checkoutKey(line: CheckoutLine): string {
    return `${line.kind}:${line.id}`;
  }

  isCheckoutPicked(line: CheckoutLine): boolean {
    return this.checkoutPicked.has(this.checkoutKey(line));
  }

  toggleCheckoutLine(line: CheckoutLine): void {
    if (line.settled) return;

    const key = this.checkoutKey(line);
    if (this.checkoutPicked.has(key)) this.checkoutPicked.delete(key);
    else this.checkoutPicked.add(key);

    // Tendering normally means "what these lines come to", so it follows the
    // ticks until the clerk types over it.
    this.checkoutTendered = this.checkoutDue > 0 ? this.checkoutDue : null;
  }

  /**
   * Keeps the tendered box on the amount the patient is now being asked for.
   * Without this a discount keyed in after the ticks leaves the old figure
   * sitting there and the panel reports change the patient is not owed.
   */
  onCheckoutDiscountChange(): void {
    this.checkoutTendered = this.checkoutDue > 0 ? this.checkoutDue : null;
  }

  get checkoutLines(): CheckoutLine[] {
    return this.checkoutVisit?.lines ?? [];
  }

  /** What the ticked lines still owe between them. */
  get checkoutPickedTotal(): number {
    return this.checkoutLines
      .filter((l) => this.isCheckoutPicked(l))
      .reduce((sum, l) => sum + l.balance, 0);
  }

  get checkoutPickedCount(): number {
    return this.checkoutLines.filter((l) => this.isCheckoutPicked(l)).length;
  }

  /**
   * What the patient actually hands over: the ticked lines less the discount.
   *
   * The clerk needs this on the panel whenever a discount is keyed in, or the
   * three numbers in front of them do not reconcile — ₱470 owed and ₱50
   * change from ₱500 reads like an error unless the ₱450 between them is
   * shown too.
   */
  get checkoutDue(): number {
    const due = this.checkoutPickedTotal - (this.checkoutDiscount ?? 0);
    return due > 0 ? due : 0;
  }

  /** Whether a discount is in play, and so whether the due line is worth room. */
  get hasCheckoutDiscount(): boolean {
    return (this.checkoutDiscount ?? 0) > 0;
  }

  /** What the patient hands over, less what is due. */
  get checkoutChange(): number {
    const tendered = this.checkoutTendered ?? 0;
    return tendered > this.checkoutDue ? tendered - this.checkoutDue : 0;
  }

  get canTakeCheckoutPayment(): boolean {
    return (
      !!this.checkoutVisit &&
      !this.isCheckoutSaving &&
      this.checkoutPickedCount > 0 &&
      (this.checkoutTendered ?? 0) > 0
    );
  }

  /** How far through the batch the counter is, for the panel's heading. */
  get checkoutPosition(): string {
    return `${this.checkoutIndex + 1} of ${this.checkoutQueue.length}`;
  }

  /** How many patients this batch registered; the queue itself stays private. */
  get checkoutQueueLength(): number {
    return this.checkoutQueue.length;
  }

  get hasMoreToCheckout(): boolean {
    return this.checkoutIndex < this.checkoutQueue.length - 1;
  }

  takeCheckoutPayment(): void {
    if (!this.checkoutVisit || !this.canTakeCheckoutPayment) return;

    const lines = this.checkoutLines
      .filter((l) => this.isCheckoutPicked(l))
      .map((l) => ({ kind: l.kind, id: l.id }));

    this.isCheckoutSaving = true;
    this.checkoutError = '';

    this.apiService
      .post<{ billNumber: string }>('billing', {
        visitId: this.checkoutVisit.id,
        discountAmount: this.checkoutDiscount ?? 0,
        amountPaid: this.checkoutTendered ?? 0,
        paymentMethod: this.checkoutMethod,
        notes: '',
        lines,
      })
      .subscribe({
        next: (bill) => {
          this.checkoutReceipts.push(bill.billNumber);
          this.isCheckoutSaving = false;
          this.advanceCheckout();
        },
        error: (err) => {
          this.checkoutError = err?.error?.message ?? 'The payment could not be recorded.';
          this.isCheckoutSaving = false;
          this.cdr.markForCheck();
        },
      });
  }

  /** Leaves this patient unpaid and moves on; the charge stands either way. */
  skipCheckoutPatient(): void {
    this.advanceCheckout();
  }

  private advanceCheckout(): void {
    this.checkoutIndex += 1;

    if (this.checkoutIndex >= this.checkoutQueue.length) {
      this.finishCheckout();
      return;
    }

    this.loadCheckoutVisit();
  }

  /**
   * Closes the panel and clears the desk for the next patient. Says what was
   * taken, because a clerk who skipped somebody needs to know the batch is
   * registered regardless.
   */
  private finishCheckout(): void {
    const registered = this.checkoutQueue.length;
    const paid = this.checkoutReceipts.length;

    this.isCheckoutOpen = false;
    this.checkoutQueue = [];
    this.checkoutVisit = null;
    this.resetCheckoutPayment();
    this.resetBatch();

    const patients = `${registered} ${registered === 1 ? 'patient' : 'patients'}`;
    this.flashSuccess(
      paid === 0
        ? `Registered ${patients}. Nothing paid yet — settle from Service Payments.`
        : paid === registered
          ? `Registered and paid for ${patients}. Ready for the next.`
          : `Registered ${patients}, ${paid} paid. The rest can be settled later.`
    );
    this.cdr.markForCheck();
  }

  /** Abandons the payment step. What was registered stays registered. */
  closeCheckout(): void {
    if (this.isCheckoutSaving) return;
    this.finishCheckout();
  }

  private resetCheckoutPayment(): void {
    this.checkoutPicked = new Set<string>();
    this.checkoutTendered = null;
    this.checkoutDiscount = null;
    this.checkoutMethod = 'Cash';
  }

  cancel(): void {
    // Nowhere to go back to on the Cashier Desk — clear and start fresh instead.
    if (this.onCashier) {
      this.resetBatch();
      this.cdr.markForCheck();
      return;
    }
    this.router.navigate(['/app/lab-results']);
  }

  /** True when this screen is serving the Cashier Desk route. */
  private get onCashier(): boolean {
    return this.router.url.split('?')[0].startsWith('/app/cashier');
  }

  /** Clears the batch back to an empty state for the next patient. */
  private resetBatch(): void {
    this.entries = [];
    this.activeIndex = 0;
    this.patientSearch = '';
    this.patientOptions = [];
    this.testSearch = '';
    this.errorMessage = '';
    this.referringDoctorId = null;
    this.doctorResults = [];
    this.visitForm.reset({ referringPhysician: '', purposeOfVisit: '', notes: '' });
  }

  private flashSuccess(message: string): void {
    this.successMessage = message;
    clearTimeout(this.successTimer);
    this.successTimer = setTimeout(() => {
      this.successMessage = '';
      this.cdr.markForCheck();
    }, 4000);
  }

  initials(patient: PatientOption): string {
    return `${patient.firstName?.[0] ?? ''}${patient.lastName?.[0] ?? ''}`.toLowerCase();
  }
}
