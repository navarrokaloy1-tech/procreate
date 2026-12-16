import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { ApiService } from '../../../../core/services/api';
import { ToastService } from '../../../../core/services/toast';
import { ConfirmService } from '../../../../core/services/confirm';

/** One thing the patient is being charged for: a test, or a service. */
export interface ChargeLine {
  kind: 'test' | 'service';
  id: number;
  description: string;
  category: string;
  charged: number;
  paid: number;
  balance: number;
  settled: boolean;
  cancelled: boolean;
  removable: boolean;
  status: string;
}

export interface CashierVisit {
  id: number;
  visitCode: string;
  visitDate: string;
  purpose: string;
  status: string;
  patientId: number;
  patientCode: string;
  patientName: string;
  total: number;
  paid: number;
  credit: number;
  balance: number;
  paymentStatus: string;
  settled: boolean;
  lines: ChargeLine[];
  cancelledLines: ChargeLine[];
}

export interface CatalogueService {
  id: number;
  code: string;
  name: string;
  category: string;
  price: number;
}

/**
 * The counter's screen: every service a patient was given on one visit, what
 * each costs, and which of them have been paid for.
 *
 * The cashier could already take money against a visit, but only as a lump
 * sum, and only for its lab tests — a consultation was free of charge as far
 * as the system was concerned. Here each line is settled on its own, so a
 * patient can pay for the scan now and the consultation on the way out, and
 * the Diagnostics console can tell which of the two it may release.
 */
@Component({
  selector: 'app-service-payments',
  standalone: false,
  templateUrl: './service-payments.html',
  styleUrl: './service-payments.scss',
})
export class ServicePaymentsComponent implements OnInit {
  visits: CashierVisit[] = [];
  services: CatalogueService[] = [];

  selected: CashierVisit | null = null;

  isLoading = false;
  isSaving = false;
  errorMessage = '';

  // --- filters -----------------------------------------------------------

  query = '';
  showSettled = false;

  // --- the payment being taken -------------------------------------------

  /** Which lines this payment is for, keyed "kind:id" so the two never clash. */
  picked = new Set<string>();

  amountTendered: number | null = null;
  discount: number | null = null;
  paymentMethod = 'Cash';

  readonly paymentMethods = ['Cash', 'GCash', 'Card', 'Bank Transfer', 'HMO'];

  // --- adding a charge ---------------------------------------------------

  isAddingCharge = false;
  newChargeServiceId: number | null = null;
  newChargeAmount: number | null = null;

  constructor(
    private api: ApiService,
    private toast: ToastService,
    private confirm: ConfirmService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.loadVisits();
    this.loadServices();
  }

  // ----------------------------------------------------------
  // Loading
  // ----------------------------------------------------------

  loadVisits(): void {
    this.isLoading = true;
    this.errorMessage = '';

    this.api
      .get<{ data: CashierVisit[] }>('cashier/visits', {
        query: this.query.trim(),
        status: this.showSettled ? 'all' : 'unsettled',
        pageSize: 50,
      })
      .subscribe({
        next: (response) => {
          this.visits = response.data ?? [];

          // Keep the cashier on the patient they were serving if that visit
          // is still in the list; losing it on every refresh would mean
          // re-finding them after each payment.
          const keep = this.selected?.id;
          this.selected = this.visits.find((v) => v.id === keep) ?? null;

          this.isLoading = false;
          this.cdr.markForCheck();
        },
        error: () => {
          this.errorMessage = 'The consultations could not be loaded.';
          this.isLoading = false;
          this.cdr.markForCheck();
        },
      });
  }

  private loadServices(): void {
    this.api.get<{ data: CatalogueService[] }>('cashier/services').subscribe({
      next: (response) => {
        this.services = response.data ?? [];
        this.cdr.markForCheck();
      },
      error: () => {
        // The list is only needed to add a charge; the rest of the screen
        // works without it, so this does not raise an error banner.
      },
    });
  }

  onSearch(): void {
    this.loadVisits();
  }

  toggleSettled(): void {
    this.showSettled = !this.showSettled;
    this.loadVisits();
  }

  // ----------------------------------------------------------
  // Choosing a visit and its lines
  // ----------------------------------------------------------

  select(visit: CashierVisit): void {
    this.selected = visit;
    this.resetPayment();
    this.cdr.markForCheck();
  }

  key(line: ChargeLine): string {
    return `${line.kind}:${line.id}`;
  }

  isPicked(line: ChargeLine): boolean {
    return this.picked.has(this.key(line));
  }

  togglePick(line: ChargeLine): void {
    if (line.settled) return;

    const key = this.key(line);
    if (this.picked.has(key)) this.picked.delete(key);
    else this.picked.add(key);

    // Tendering normally means "what these lines come to", so it follows the
    // ticks until the cashier types over it.
    this.amountTendered = this.pickedTotal > 0 ? this.pickedTotal : null;
  }

  pickAllUnpaid(): void {
    const unpaid = (this.selected?.lines ?? []).filter((l) => !l.settled);
    const allPicked = unpaid.length > 0 && unpaid.every((l) => this.isPicked(l));

    this.picked.clear();
    if (!allPicked) unpaid.forEach((l) => this.picked.add(this.key(l)));

    this.amountTendered = this.pickedTotal > 0 ? this.pickedTotal : null;
  }

  /** What the ticked lines still owe between them. */
  get pickedTotal(): number {
    return (this.selected?.lines ?? [])
      .filter((l) => this.isPicked(l))
      .reduce((sum, l) => sum + l.balance, 0);
  }

  get pickedCount(): number {
    return (this.selected?.lines ?? []).filter((l) => this.isPicked(l)).length;
  }

  get unpaidLines(): ChargeLine[] {
    return (this.selected?.lines ?? []).filter((l) => !l.settled);
  }

  /** What the patient hands over, less what the ticked lines come to. */
  get change(): number {
    const owed = this.pickedTotal - (this.discount ?? 0);
    const tendered = this.amountTendered ?? 0;
    return tendered > owed ? tendered - owed : 0;
  }

  get canTakePayment(): boolean {
    return (
      !!this.selected &&
      !this.isSaving &&
      (this.amountTendered ?? 0) > 0 &&
      this.pickedCount > 0
    );
  }

  private resetPayment(): void {
    this.picked.clear();
    this.amountTendered = null;
    this.discount = null;
    this.paymentMethod = 'Cash';
    this.isAddingCharge = false;
    this.newChargeServiceId = null;
    this.newChargeAmount = null;
  }

  // ----------------------------------------------------------
  // Taking the payment
  // ----------------------------------------------------------

  takePayment(): void {
    if (!this.selected || !this.canTakePayment) return;

    const lines = (this.selected.lines ?? [])
      .filter((l) => this.isPicked(l))
      .map((l) => ({ kind: l.kind, id: l.id }));

    this.isSaving = true;
    this.errorMessage = '';

    this.api
      .post<{ billNumber: string }>('billing', {
        visitId: this.selected.id,
        discountAmount: this.discount ?? 0,
        amountPaid: this.amountTendered ?? 0,
        paymentMethod: this.paymentMethod,
        notes: '',
        lines,
      })
      .subscribe({
        next: (bill) => {
          this.toast.success(`Payment taken — receipt ${bill.billNumber}.`);
          this.isSaving = false;
          this.resetPayment();
          this.refreshSelected();
        },
        error: (err) => {
          this.errorMessage =
            err?.error?.message ?? 'The payment could not be recorded.';
          this.isSaving = false;
          this.cdr.markForCheck();
        },
      });
  }

  private refreshSelected(): void {
    if (!this.selected) {
      this.loadVisits();
      return;
    }

    this.api.get<CashierVisit>(`cashier/visits/${this.selected.id}`).subscribe({
      next: (visit) => {
        this.selected = visit;
        this.visits = this.visits.map((v) => (v.id === visit.id ? visit : v));
        this.cdr.markForCheck();
      },
      error: () => this.loadVisits(),
    });
  }

  // ----------------------------------------------------------
  // Charging for a service
  // ----------------------------------------------------------

  startAddCharge(): void {
    this.isAddingCharge = true;
    this.newChargeServiceId = null;
    this.newChargeAmount = null;
  }

  cancelAddCharge(): void {
    this.isAddingCharge = false;
  }

  onServiceChange(): void {
    const service = this.services.find((s) => s.id === Number(this.newChargeServiceId));
    this.newChargeAmount = service ? service.price : null;
  }

  addCharge(): void {
    if (!this.selected || this.newChargeServiceId === null) return;

    this.isSaving = true;
    this.errorMessage = '';

    this.api
      .post<CashierVisit>(`cashier/visits/${this.selected.id}/charges`, {
        productId: Number(this.newChargeServiceId),
        amount: this.newChargeAmount,
      })
      .subscribe({
        next: (visit) => {
          this.selected = visit;
          this.visits = this.visits.map((v) => (v.id === visit.id ? visit : v));
          this.isSaving = false;
          this.isAddingCharge = false;
          this.toast.success('Charge added.');
          this.cdr.markForCheck();
        },
        error: (err) => {
          this.errorMessage = err?.error?.message ?? 'The charge could not be added.';
          this.isSaving = false;
          this.cdr.markForCheck();
        },
      });
  }

  async removeCharge(line: ChargeLine): Promise<void> {
    if (!this.selected || line.kind !== 'service') return;

    const paidWarning =
      line.paid > 0
        ? ` ${this.peso(line.paid)} has been paid on it; that stays on the consultation as credit.`
        : '';

    const ok = await this.confirm.ask({
      title: 'Take this charge off?',
      message: `${line.description} will come off ${this.selected.visitCode}.${paidWarning}`,
      confirmLabel: 'Take it off',
      tone: 'danger',
    });
    if (!ok) return;

    this.isSaving = true;

    this.api.delete<CashierVisit>(`cashier/charges/${line.id}`).subscribe({
      next: (visit) => {
        this.selected = visit;
        this.visits = this.visits.map((v) => (v.id === visit.id ? visit : v));
        this.picked.delete(this.key(line));
        this.isSaving = false;
        this.cdr.markForCheck();
      },
      error: (err) => {
        this.errorMessage = err?.error?.message ?? 'The charge could not be taken off.';
        this.isSaving = false;
        this.cdr.markForCheck();
      },
    });
  }

  // ----------------------------------------------------------
  // Display
  // ----------------------------------------------------------

  peso(amount: number): string {
    return `₱${(amount ?? 0).toLocaleString('en-PH', {
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    })}`;
  }

  statusClass(status: string): string {
    switch (status) {
      case 'Paid':
        return 'status-badge--success';
      case 'Partial':
        return 'status-badge--warning';
      default:
        return 'status-badge--danger';
    }
  }

  lineKindLabel(line: ChargeLine): string {
    return line.kind === 'test' ? line.category || 'Diagnostic' : line.category || 'Service';
  }
}
