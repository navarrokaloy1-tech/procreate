import { ChangeDetectorRef } from '@angular/core';
import { of, throwError } from 'rxjs';

import { CashierVisit, ChargeLine, ServicePaymentsComponent } from './service-payments';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

/**
 * The counter's screen, driven through its own methods.
 *
 * What matters here is that a payment says which lines it settles. The
 * release gate reads that, so a tick going to the wrong line is not a
 * display problem — it decides which results a patient gets handed.
 */

class ApiStub {
  posts: { path: string; body: any }[] = [];
  deletes: string[] = [];

  visits: CashierVisit[] = [];
  services = [{ id: 1, code: 'CONS', name: 'Consultation Fee', category: 'Consultation', price: 600 }];

  /** What a reload of one visit answers with, when set. */
  reloaded: CashierVisit | null = null;

  postFails: unknown = null;

  get<T>(path: string): any {
    if (path === 'cashier/visits') return of({ data: this.visits } as unknown as T);
    if (path === 'cashier/services') return of({ data: this.services } as unknown as T);
    return of((this.reloaded ?? this.visits[0]) as unknown as T);
  }

  post<T>(path: string, body: any): any {
    this.posts.push({ path, body });
    if (this.postFails) return throwError(() => this.postFails);
    if (path.includes('/charges')) return of((this.reloaded ?? this.visits[0]) as unknown as T);
    return of({ billNumber: 'BL-TEST-0001' } as unknown as T);
  }

  delete<T>(path: string): any {
    this.deletes.push(path);
    return of((this.reloaded ?? this.visits[0]) as unknown as T);
  }
}

class ToastStub {
  successes: string[] = [];
  errors: string[] = [];
  success(message: string) { this.successes.push(message); }
  error(message: string) { this.errors.push(message); }
}

class ConfirmStub {
  answer = true;
  asked: unknown[] = [];
  async ask(options: unknown) {
    this.asked.push(options);
    return this.answer;
  }
}

function line(partial: Partial<ChargeLine> = {}): ChargeLine {
  return {
    kind: 'test',
    id: 1,
    description: 'Creatinine',
    category: 'Laboratory',
    charged: 350,
    paid: 0,
    balance: 350,
    settled: false,
    cancelled: false,
    removable: true,
    status: 'Ordered',
    ...partial,
  };
}

function visit(lines: ChargeLine[]): CashierVisit {
  const total = lines.reduce((sum, l) => sum + l.charged, 0);
  const paid = lines.reduce((sum, l) => sum + l.paid, 0);

  return {
    id: 4,
    visitCode: 'VS-TEST-0004',
    visitDate: '2026-12-16T00:00:00',
    purpose: 'Diagnostic imaging',
    status: 'Registered',
    patientId: 1,
    patientCode: 'P-1',
    patientName: 'Maria Santos',
    total,
    paid,
    credit: 0,
    balance: total - paid,
    paymentStatus: paid >= total ? 'Paid' : paid > 0 ? 'Partial' : 'Unpaid',
    settled: paid >= total,
    lines,
    cancelledLines: [],
  };
}

function build(lines: ChargeLine[]) {
  const api = new ApiStub();
  const toast = new ToastStub();
  const confirm = new ConfirmStub();
  const cdr = { markForCheck: () => {} } as ChangeDetectorRef;

  api.visits = [visit(lines)];

  const page = new ServicePaymentsComponent(
    api as unknown as ApiService,
    toast as unknown as ToastService,
    confirm as unknown as ConfirmService,
    cdr
  );

  page.ngOnInit();
  page.select(api.visits[0]);

  return { page, api, toast, confirm };
}

describe('ServicePaymentsComponent', () => {
  it('ticks nothing until the cashier says what the payment is for', () => {
    const { page } = build([line()]);

    expect(page.pickedCount).toBe(0);
    expect(page.canTakePayment).toBe(false);
  });

  it('adds up only what has been ticked', () => {
    const consultation = line({ kind: 'service', id: 1, description: 'Consultation Fee', charged: 600, balance: 600 });
    const { page } = build([consultation, line()]);

    page.togglePick(consultation);

    expect(page.pickedCount).toBe(1);
    expect(page.pickedTotal).toBe(600);
  });

  it('offers the ticked total as the amount to take', () => {
    const consultation = line({ kind: 'service', id: 1, charged: 600, balance: 600 });
    const { page } = build([consultation]);

    page.togglePick(consultation);

    expect(page.amountTendered).toBe(600);
  });

  it('will not tick a line that is already paid for', () => {
    const settled = line({ paid: 350, balance: 0, settled: true });
    const { page } = build([settled]);

    page.togglePick(settled);

    expect(page.pickedCount).toBe(0);
  });

  it('leaves settled lines alone when everything owing is ticked', () => {
    const settled = line({ id: 1, paid: 350, balance: 0, settled: true });
    const owing = line({ id: 2, description: 'Pelvic Ultrasound', charged: 1300, balance: 1300 });
    const { page } = build([settled, owing]);

    page.pickAllUnpaid();

    expect(page.pickedCount).toBe(1);
    expect(page.pickedTotal).toBe(1300);
  });

  it('hands back change against what was ticked, not the whole consultation', () => {
    // 1,000 for a 600 consultation is 400 back — the 350 test the cashier
    // did not tick is not quietly settled out of the difference.
    const consultation = line({ kind: 'service', id: 1, charged: 600, balance: 600 });
    const { page } = build([consultation, line()]);

    page.togglePick(consultation);
    page.amountTendered = 1000;

    expect(page.change).toBe(400);
  });

  it('sends the ticked lines with the payment', () => {
    const consultation = line({ kind: 'service', id: 7, charged: 600, balance: 600 });
    const { page, api } = build([consultation, line({ id: 3 })]);

    page.togglePick(consultation);
    page.takePayment();

    const payment = api.posts.find((p) => p.path === 'billing');
    expect(payment).toBeTruthy();
    expect(payment!.body.lines).toEqual([{ kind: 'service', id: 7 }]);
    expect(payment!.body.amountPaid).toBe(600);
  });

  it('says so when the payment is refused', () => {
    const consultation = line({ kind: 'service', id: 7, charged: 600, balance: 600 });
    const { page, api } = build([consultation]);

    api.postFails = { error: { message: 'That consultation was cancelled.' } };

    page.togglePick(consultation);
    page.takePayment();

    expect(page.errorMessage).toBe('That consultation was cancelled.');
  });

  it('prices a new charge from the service picked', () => {
    const { page } = build([line()]);

    page.startAddCharge();
    page.newChargeServiceId = 1;
    page.onServiceChange();

    expect(page.newChargeAmount).toBe(600);
  });

  it('asks before taking a paid-for charge off, and says where the money goes', async () => {
    const consultation = line({
      kind: 'service', id: 7, charged: 600, paid: 600, balance: 0, settled: true,
    });
    const { page, confirm, api } = build([consultation]);

    await page.removeCharge(consultation);

    expect(confirm.asked.length).toBe(1);
    expect((confirm.asked[0] as any).message).toContain('credit');
    expect(api.deletes).toEqual(['cashier/charges/7']);
  });

  it('does not take a charge off when the cashier backs out', async () => {
    const consultation = line({ kind: 'service', id: 7, charged: 600, balance: 600 });
    const { page, confirm, api } = build([consultation]);

    confirm.answer = false;
    await page.removeCharge(consultation);

    expect(api.deletes).toEqual([]);
  });
});
