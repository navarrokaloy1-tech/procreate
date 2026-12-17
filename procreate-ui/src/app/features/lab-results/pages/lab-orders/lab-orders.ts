import { Component, OnInit, OnDestroy, ChangeDetectorRef } from '@angular/core';
import { Router } from '@angular/router';
import { Subject, Subscription } from 'rxjs';
import { debounceTime, distinctUntilChanged } from 'rxjs/operators';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

export interface LabOrder {
  id: number;
  orderCode: string;
  visitCode: string;
  patientId: number;
  /** "Dela Cruz, Juan" - the listing form the API formats. */
  patientName: string;
  /** The stored name parts. Sorting runs on these, never on the label. */
  patientFirstName: string;
  patientLastName: string;
  patientCode: string;
  testName: string;
  testCode: string;
  department: string;
  categoryName: string;
  specimenBarcode: string;
  status: string;
  /** The label staff use: Pending | In Progress | For Reading | Completed. */
  stage: string;
  isAbnormal: boolean;
  /** 'parameters' for measured tests, 'narrative' for studies that are read. */
  resultKind: string;
  /** Whether this study files images - see the API's LabImaging. */
  allowsImages: boolean;
  orderedDate: string;
  collectedDate: string | null;
  releasedDate: string | null;
}

interface DepartmentTab {
  name: string;
  count: number;
}

@Component({
  selector: 'app-lab-orders',
  standalone: false,
  templateUrl: './lab-orders.html',
  styleUrl: './lab-orders.scss',
})
export class LabOrders implements OnInit, OnDestroy {
  orders: LabOrder[] = [];
  isLoading = false;

  /** Department tabs come from the API so the counts stay honest. */
  departments: DepartmentTab[] = [];
  activeDepartment = 'Laboratory';

  /**
   * The console opens on In Progress: what the desk needs is the work in
   * hand, not a list of everything ever ordered.
   */
  static readonly DEFAULT_STAGE = 'In Progress';

  /** Used until the API answers, and if it never does. */
  static readonly DEFAULT_STAGES =
    ['Pending', 'In Progress', 'For Reading', 'Completed', 'Cancelled', 'All Orders'];

  /**
   * The stage tabs for the department in view, in the order the API serves
   * them: the working stages first and All Orders last. The laboratory has no
   * For Reading tab at all - a med-tech encodes the result and the order
   * stays In Progress until it is released - so the strip is per department
   * rather than a fixed list here.
   */
  stageFilters: string[] = [...LabOrders.DEFAULT_STAGES];

  activeStage = LabOrders.DEFAULT_STAGE;

  searchTerm = '';

  pageIndex = 0;
  pageSize = 10;
  readonly pageSizeOptions = [5, 10, 15, 20];

  // --- Scan-to-find ---
  isScannerOpen = false;
  scanError = '';
  /** The code currently narrowing the list, shown as a removable chip. */
  scanFilter = '';
  /** What the scanned code matched, so the chip can say so. */
  scanFilterLabel = '';

  private searchSubject = new Subject<string>();
  private subscriptions = new Subscription();

  constructor(
    private apiService: ApiService,
    private router: Router,
    private cdr: ChangeDetectorRef,
    private confirm: ConfirmService,
    private toast: ToastService
  ) {}

  ngOnInit(): void {
    const searchSub = this.searchSubject
      .pipe(debounceTime(300), distinctUntilChanged())
      .subscribe((term) => {
        this.searchTerm = term;
        this.pageIndex = 0;
        this.loadOrders();
        this.cdr.markForCheck();
      });

    this.subscriptions.add(searchSub);
    this.loadDepartments();
    this.loadStages();
    this.loadOrders();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  loadDepartments(): void {
    this.apiService.get<DepartmentTab[]>('lab/departments').subscribe({
      next: (departments) => {
        this.departments = Array.isArray(departments) ? departments : [];
        // A role scoped to specific departments may not include the default
        // tab, so fall back to the first one it is allowed to see.
        if (this.departments.length > 0 &&
            !this.departments.some((d) => d.name === this.activeDepartment)) {
          this.activeDepartment = this.departments[0].name;
          this.loadOrders();
        }
        this.cdr.markForCheck();
      },
      error: () => {
        // Without counts the tabs are still usable, so fall back to the
        // four known service lines rather than leaving the strip empty.
        this.departments = ['Laboratory', 'Imaging', 'Heart Station'].map(
          (name) => ({ name, count: 0 })
        );
        this.cdr.markForCheck();
      },
    });
  }

  /**
   * The stage tabs this department offers. Asked of the API rather than
   * decided here, so the laboratory's missing reading step is settled in one
   * place - the same code that maps a stored status to a stage label.
   */
  loadStages(): void {
    this.apiService
      .get<{ stages: string[]; defaultStage: string }>('lab/stages', {
        department: this.activeDepartment,
      })
      .subscribe({
        next: (response) => {
          this.stageFilters = Array.isArray(response?.stages) && response.stages.length > 0
            ? response.stages
            : [...LabOrders.DEFAULT_STAGES];

          // A tab that has just gone cannot stay selected.
          if (!this.stageFilters.includes(this.activeStage)) {
            this.activeStage = this.stageFilters.includes(LabOrders.DEFAULT_STAGE)
              ? LabOrders.DEFAULT_STAGE
              : this.stageFilters[0];
            this.pageIndex = 0;
            this.loadOrders();
          }
          this.cdr.markForCheck();
        },
        error: () => {
          this.stageFilters = [...LabOrders.DEFAULT_STAGES];
          this.cdr.markForCheck();
        },
      });
  }

  loadOrders(): void {
    this.isLoading = true;
    this.apiService
      .get<LabOrder[]>('lab/orders', {
        department: this.activeDepartment,
        status: this.activeStage === 'All Orders' ? '' : this.activeStage,
        search: this.searchTerm,
      })
      .subscribe({
        next: (response) => {
          this.orders = Array.isArray(response) ? response : [];
          this.isLoading = false;
          this.cdr.markForCheck();
        },
        error: () => {
          this.orders = [];
          this.isLoading = false;
          this.cdr.markForCheck();
        },
      });
  }

  onDepartmentChange(department: string): void {
    if (this.activeDepartment === department) return;

    // A scan matched an order in the department it was found in; carrying the
    // chip across tabs would show an empty list under a filter that looks live.
    this.clearScanFilter();
    this.activeDepartment = department;
    // Every tab opens on the work in hand, as the module itself does.
    this.activeStage = LabOrders.DEFAULT_STAGE;
    this.pageIndex = 0;
    this.loadStages();
    this.loadOrders();
  }

  onStageChange(stage: string): void {
    this.activeStage = stage;
    this.pageIndex = 0;
    this.loadOrders();
  }

  onSearch(term: string): void {
    this.searchSubject.next(term);
  }

  clearFilters(): void {
    this.searchTerm = '';
    this.activeStage = LabOrders.DEFAULT_STAGE;
    this.clearScanFilter();
    this.loadOrders();
  }

  newOrder(): void {
    this.router.navigate(['/app/visits/new']);
  }

  // ----------------------------------------------------------
  // Row actions
  // ----------------------------------------------------------

  /** Label for the first step: the lab draws a specimen, the others do not. */
  collectLabel(order: LabOrder): string {
    return order.department === 'Laboratory' ? 'Collect Specimen' : 'Start Study';
  }

  /** Label for the reading step, which is measurement in the lab and prose elsewhere. */
  encodeLabel(order: LabOrder): string {
    return order.resultKind === 'parameters' ? 'Encode Results' : 'Enter Findings';
  }

  async collectSpecimen(order: LabOrder): Promise<void> {
    const isLab = order.department === 'Laboratory';
    const confirmed = await this.confirm.ask({
      title: isLab ? 'Collect specimen' : 'Start study',
      message: isLab
        ? 'Confirm specimen collection for this order?'
        : 'Mark this study as started?',
      confirmLabel: isLab ? 'Collect' : 'Start',
      tone: 'primary',
    });
    if (!confirmed) return;

    this.apiService.post<void>('lab/orders/' + order.id + '/collect', {}).subscribe({
      next: () => {
        this.loadOrders();
        this.loadDepartments();
        this.cdr.markForCheck();
      },
      error: () => {
        window.alert('Failed to update the order. Please try again.');
        this.cdr.markForCheck();
      },
    });
  }

  openOrder(orderId: number): void {
    this.router.navigate(['/app/lab-results', orderId]);
  }

  openPatient(order: LabOrder, event: MouseEvent): void {
    event.stopPropagation();
    this.router.navigate(['/app/patients', order.patientId]);
  }

  // ----------------------------------------------------------
  // Scan to find
  // ----------------------------------------------------------

  openScanner(): void {
    this.scanError = '';
    this.isScannerOpen = true;
  }

  closeScanner(): void {
    this.isScannerOpen = false;
    this.scanError = '';
  }

  /**
   * Accepts a specimen barcode, an order code, or a patient QR. The list for
   * this department is already loaded, so matching happens here rather than
   * round-tripping.
   */
  onScanned(raw: string): void {
    const code = this.normaliseScan(raw);
    if (!code) return;

    // A card carries a random token rather than anything printed on an
    // order, so it has to be turned into a patient code before the loaded
    // list can be searched at all.
    if (this.isCardPayload(raw)) {
      this.apiService.get<{ patientCode: string }>(
        `patients/by-code/${encodeURIComponent(raw.trim())}`
      ).subscribe({
        next: (patient) => {
          this.matchScan(patient.patientCode);
          this.cdr.markForCheck();
        },
        error: () => {
          this.scanError = 'That card is not linked to a patient record.';
          this.cdr.markForCheck();
        },
      });
      return;
    }

    this.matchScan(code);
  }

  /** Finds what a scanned code refers to, in the order it is most likely to. */
  private matchScan(code: string): void {
    const lower = code.toLowerCase();

    const specimen = this.orders.find((o) => o.specimenBarcode?.toLowerCase() === lower);
    if (specimen) {
      this.applyScan(code, `Specimen ${specimen.specimenBarcode} — ${specimen.testName}`);
      return;
    }

    const order = this.orders.find((o) => o.orderCode?.toLowerCase() === lower);
    if (order) {
      this.applyScan(code, `Order ${order.orderCode} — ${order.testName}`);
      return;
    }

    const patientOrders = this.orders.filter((o) => o.patientCode?.toLowerCase() === lower);
    if (patientOrders.length > 0) {
      this.applyScan(
        code,
        `${patientOrders[0].patientName} — ${patientOrders.length} order${
          patientOrders.length === 1 ? '' : 's'
        }`
      );
      return;
    }

    // A patient with no orders here is a different problem from an unknown
    // code, so say which one it is — and name the tab being searched.
    this.apiService.get<{ firstName: string; lastName: string }>(
      `patients/by-code/${encodeURIComponent(code)}`
    ).subscribe({
      next: (patient) => {
        this.scanError =
          `${patient.firstName} ${patient.lastName} has no ${this.activeDepartment} orders` +
          (this.activeStage === 'All Orders' ? '.' : ` under the "${this.activeStage}" filter.`);
        this.cdr.markForCheck();
      },
      error: () => {
        this.scanError = `Nothing matches "${code}".`;
        this.cdr.markForCheck();
      },
    });
  }

  private applyScan(code: string, label: string): void {
    this.scanFilter = code;
    this.scanFilterLabel = label;
    this.pageIndex = 0;
    this.scanError = '';
    this.isScannerOpen = false;
  }

  /** Strips a "patient:" scheme so a card carrying one still matches. */
  private normaliseScan(raw: string): string {
    const trimmed = (raw ?? '').trim();
    const scheme = 'patient:';
    return trimmed.toLowerCase().startsWith(scheme)
      ? trimmed.slice(scheme.length).trim()
      : trimmed;
  }

  /** Whether the payload came off a printed patient card. */
  private isCardPayload(raw: string): boolean {
    return (raw ?? '').trim().toLowerCase().startsWith('procreate-card:');
  }

  clearScanFilter(): void {
    this.scanFilter = '';
    this.scanFilterLabel = '';
    this.pageIndex = 0;
  }

  // ----------------------------------------------------------
  // Presentation
  // ----------------------------------------------------------

  departmentIcon(department: string): string {
    switch (department) {
      case 'Imaging':
        return 'scan';
      case 'Ultrasound':
        return 'waves';
      case 'Heart Station':
        return 'activity';
      default:
        return 'flask';
    }
  }

  /**
   * Cancels an order and puts back whatever it drew out of the store.
   *
   * The desk is told that is what will happen before it happens: the stock
   * going back is the part that is easy to miss and hard to unpick, and it is
   * the reason this is not simply a status change.
   */
  async cancelOrder(order: LabOrder): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Cancel this order',
      message: `Cancel ${order.testName} for ${order.patientName}?`,
      detail:
        'Anything this test draws from the store goes back on the shelf, and ' +
        'the order can no longer be collected or resulted.',
      confirmLabel: 'Cancel order',
      cancelLabel: 'Keep it',
      tone: 'danger',
    });
    if (!confirmed) return;

    this.apiService
      .post<{ itemsReturned: number }>(`lab/orders/${order.id}/cancel`, {})
      .subscribe({
        next: result => {
          const n = result.itemsReturned;
          const plural = n === 1 ? '' : 's';
          this.toast.success(
            n > 0
              ? `Order cancelled. ${n} item${plural} put back in stock.`
              : 'Order cancelled.');
          this.loadOrders();
        },
        error: err => {
          this.toast.error(err?.error?.message ?? 'That order could not be cancelled.');
          this.cdr.markForCheck();
        },
      });
  }

  stagePill(stage: string): string {
    switch (stage) {
      // Quieter than Pending on purpose: the patient is not here yet, so the
      // row is something to know about rather than something to act on.
      case 'Booked':
        return 'pill pill--neutral';
      case 'Pending':
        return 'pill pill--warning';
      case 'In Progress':
        return 'pill pill--info';
      case 'For Reading':
        return 'pill pill--primary';
      case 'Completed':
        return 'pill pill--success';
      case 'Cancelled':
        return 'pill pill--danger';
      default:
        return 'pill';
    }
  }

  /**
   * Two-letter monogram for the row avatar, built from the stored name parts
   * rather than from the label: splitting "Dela Cruz, Juan" on spaces would
   * give DC, which is neither of their initials.
   */
  initials(order: { patientFirstName?: string; patientLastName?: string }): string {
    const first = (order.patientFirstName ?? '').trim();
    const last = (order.patientLastName ?? '').trim();
    return `${last[0] ?? ''}${first[0] ?? ''}`.toUpperCase();
  }

  countFor(department: string): number {
    return this.departments.find((d) => d.name === department)?.count ?? 0;
  }

  get hasFilters(): boolean {
    return !!this.searchTerm
      || this.activeStage !== LabOrders.DEFAULT_STAGE
      || !!this.scanFilter;
  }

  // ----------------------------------------------------------
  // Paging
  // ----------------------------------------------------------

  /**
   * Orders left after a scan filter. Everything downstream — paging, counts,
   * the range readout — works off this rather than the raw list.
   */
  get visibleOrders(): LabOrder[] {
    const term = this.scanFilter.toLowerCase();

    // Filtering first, then sorting: a filtered list is still A-Z, which it
    // would not be if the sort ran only over the whole set.
    const matching = this.scanFilter
      ? this.orders.filter(
          (o) =>
            o.specimenBarcode?.toLowerCase() === term ||
            o.patientCode?.toLowerCase() === term ||
            o.orderCode?.toLowerCase() === term
        )
      : this.orders;

    return [...matching].sort(LabOrders.bySurname);
  }

  /**
   * lab/orders returns the whole filtered list, so pages are sliced here.
   * Refetching on every page change would return the same rows.
   */
  get pagedOrders(): LabOrder[] {
    const start = this.pageIndex * this.pageSize;
    return this.visibleOrders.slice(start, start + this.pageSize);
  }

  // ----------------------------------------------------------
  // Group by patient
  // ----------------------------------------------------------

  /**
   * Orders are gathered under each patient by default, rather than listed flat.
   * The desk works a patient at a time — everything ordered for whoever is in
   * front of them — and a flat list makes that a hunt down the page.
   */
  groupByPatient = true;

  /**
   * Patients whose group is open. Held the right way round: every group starts
   * folded, so a busy day opens as a readable list of names rather than a wall
   * of rows, and a patient is unfolded when somebody wants them.
   */
  private expandedPatients = new Set<number>();

  toggleGrouping(): void {
    this.groupByPatient = !this.groupByPatient;
    this.pageIndex = 0;
  }

  togglePatientGroup(patientId: number): void {
    if (this.expandedPatients.has(patientId)) this.expandedPatients.delete(patientId);
    else this.expandedPatients.add(patientId);
  }

  isGroupCollapsed(patientId: number): boolean {
    return !this.expandedPatients.has(patientId);
  }

  /** The filtered orders gathered per patient, each group alphabetical by name. */
  get patientGroups(): {
    patientId: number;
    patientName: string;
    patientFirstName: string;
    patientLastName: string;
    patientCode: string;
    orders: LabOrder[];
  }[] {
    const groups = new Map<number, {
      patientId: number;
      patientName: string;
      patientFirstName: string;
      patientLastName: string;
      patientCode: string;
      orders: LabOrder[];
    }>();

    for (const order of this.visibleOrders) {
      let group = groups.get(order.patientId);
      if (!group) {
        group = {
          patientId: order.patientId,
          patientName: order.patientName,
          patientFirstName: order.patientFirstName,
          patientLastName: order.patientLastName,
          patientCode: order.patientCode,
          orders: [],
        };
        groups.set(order.patientId, group);
      }
      group.orders.push(order);
    }

    // A-Z by surname, then by first name when two patients share one.
    // Sorted on the stored parts, never on the formatted label and never by
    // splitting a full name, so "Dela Cruz" stays one surname.
    return Array.from(groups.values()).sort(LabOrders.bySurname);
  }

  /** The module's one sort order, so every list in it agrees. */
  static bySurname(
    a: { patientLastName: string; patientFirstName: string },
    b: { patientLastName: string; patientFirstName: string },
  ): number {
    const surname = (a.patientLastName ?? '').localeCompare(
      b.patientLastName ?? '', undefined, { sensitivity: 'base' });
    if (surname !== 0) return surname;

    return (a.patientFirstName ?? '').localeCompare(
      b.patientFirstName ?? '', undefined, { sensitivity: 'base' });
  }

  onPageChange(page: number): void {
    this.pageIndex = page;
  }

  onPageSizeChange(size: string | number): void {
    // Ignore a blank or junk value: pageSize 0 would divide by zero in
    // totalPages and render an Infinity-page pager with no rows.
    const parsed = Number(size);
    if (!Number.isFinite(parsed) || parsed < 1) return;

    this.pageSize = Math.floor(parsed);
    this.pageIndex = 0;
  }

  get filteredCount(): number {
    return this.visibleOrders.length;
  }

  get rangeStart(): number {
    return this.filteredCount === 0 ? 0 : this.pageIndex * this.pageSize + 1;
  }

  get rangeEnd(): number {
    return Math.min((this.pageIndex + 1) * this.pageSize, this.filteredCount);
  }

  get totalPages(): number {
    return Math.ceil(this.filteredCount / this.pageSize);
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
