import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';

import { LabHistoryComponent, LabTestHistory } from './lab-history';
import { ApiService } from '../../services/api';
import { ToastService } from '../../services/toast';

/**
 * The component is driven through its inputs the way the chart drives it, so
 * these cover the behaviour a reader sees: which dates are on offer, which are
 * being compared, and what each one says.
 */

/** Records every path asked for, so a test can assert what was requested. */
class ApiStub {
  calls: string[] = [];
  blobCalls: string[] = [];
  response: LabTestHistory | null = null;
  shouldFail = false;
  blobShouldFail = false;

  get<T>(path: string) {
    this.calls.push(path);
    if (this.shouldFail) return throwError(() => new Error('500'));
    return of(this.response as unknown as T);
  }

  getBlob(path: string) {
    this.blobCalls.push(path);
    if (this.blobShouldFail) return throwError(() => new Error('500'));
    return of(new Blob(['%PDF-1.7'], { type: 'application/pdf' }));
  }
}

class ToastStub {
  errors: string[] = [];
  error(message: string) { this.errors.push(message); }
  success(_: string) {}
  info(_: string) {}
}

/** Dates run oldest-first here; the API is what sorts them, and it is stubbed. */
function history(partial: Partial<LabTestHistory> = {}): LabTestHistory {
  return {
    testId: 7,
    testCode: 'HGB',
    testName: 'Hemoglobin',
    department: 'Laboratory',
    categoryName: 'Hematology',
    specimen: 'Whole blood',
    resultKind: 'parameters',
    parameters: [{ id: 11, name: 'Hemoglobin', unit: 'g/dL', referenceRange: '12.0-16.0' }],
    entries: [
      run('2026-11-25', 301, '13.8', 'Normal', 13.8),
      run('2026-10-10', 202, '13.4', 'Normal', 13.4),
      run('2026-08-15', 105, '11.8', 'Low', 11.8),
    ],
    ...partial,
  };
}

function run(date: string, orderId: number, value: string, flag: string, numeric: number | null) {
  return {
    orderId,
    orderCode: `LAB-${date.replace(/-/g, '')}-${orderId}`,
    visitCode: `V-${orderId}`,
    resultDate: `${date}T08:00:00`,
    status: 'Released',
    stage: 'Completed',
    isAbnormal: flag !== 'Normal',
    resultedBy: 'Med Tech',
    narrativeFindings: '',
    values: [
      {
        parameterId: 11,
        parameterName: 'Hemoglobin',
        unit: 'g/dL',
        referenceRange: '12.0-16.0',
        value,
        flag,
        numericValue: numeric,
        remarks: '',
      },
    ],
  };
}

describe('LabHistoryComponent', () => {
  let component: LabHistoryComponent;
  let api: ApiStub;
  let toast: ToastStub;

  /** Opens the sheet on one patient and one test, as the chart does. */
  function open(patientId = 42, labTestId = 7): void {
    component.patientId = patientId;
    component.labTestId = labTestId;
    component.open = true;
    component.ngOnChanges({ open: { currentValue: true } as any });
  }

  beforeEach(async () => {
    api = new ApiStub();
    api.response = history();
    toast = new ToastStub();

    await TestBed.configureTestingModule({
      imports: [LabHistoryComponent],
      providers: [
        { provide: ApiService, useValue: api },
        { provide: ToastService, useValue: toast },
      ],
    }).compileComponents();

    component = TestBed.createComponent(LabHistoryComponent).componentInstance;
  });

  // ----------------------------------------------------------
  // Scoping: one patient, one test
  // ----------------------------------------------------------

  it('asks only for the given patient and the given test', () => {
    open(42, 7);
    expect(api.calls).toEqual(['patients/42/labs/7/history']);
  });

  it('refetches and drops the old readings when the test changes', () => {
    open(42, 7);
    api.response = history({ testId: 9, testName: 'Creatinine', entries: [] });
    component.labTestId = 9;
    component.ngOnChanges({ labTestId: { currentValue: 9 } as any });

    expect(api.calls).toEqual(['patients/42/labs/7/history', 'patients/42/labs/9/history']);
    expect(component.entryCount).toBe(0);
    expect(component.compareGroups.every((g) => g.rows.length === 0)).toBe(true);
  });

  it('refetches when the patient changes', () => {
    open(42, 7);
    component.patientId = 43;
    component.ngOnChanges({ patientId: { currentValue: 43 } as any });
    expect(api.calls[1]).toBe('patients/43/labs/7/history');
  });

  it('asks for nothing until it is opened', () => {
    component.patientId = 42;
    component.labTestId = 7;
    component.ngOnChanges({ patientId: { currentValue: 42 } as any });
    expect(api.calls).toEqual([]);
  });

  // ----------------------------------------------------------
  // Selecting dates
  // ----------------------------------------------------------

  it('keeps the dates newest first', () => {
    open();
    const dates = component.visibleEntries.map((e) => e.resultDate);
    expect(dates).toEqual(['2026-11-25T08:00:00', '2026-10-10T08:00:00', '2026-08-15T08:00:00']);
  });

  it('opens with the most recent readings already compared', () => {
    open();
    expect(component.selectedCount).toBe(3);
    expect(component.compareGroups[0].rows.length).toBe(3);
  });

  it('selects and deselects individual dates', () => {
    open();
    component.clearSelection();
    expect(component.selectedCount).toBe(0);

    component.toggle(301);
    expect(component.isSelected(301)).toBe(true);
    expect(component.compareGroups[0].rows.map((r) => r.orderId)).toEqual([301]);

    component.toggle(105);
    expect(component.selectedCount).toBe(2);
    expect(component.compareGroups[0].rows.map((r) => r.orderId)).toEqual([301, 105]);

    component.toggle(301);
    expect(component.isSelected(301)).toBe(false);
    expect(component.compareGroups[0].rows.map((r) => r.orderId)).toEqual([105]);
  });

  it('clears the whole selection', () => {
    open();
    component.clearSelection();
    expect(component.selectedCount).toBe(0);
    expect(component.compareGroups[0].rows).toEqual([]);
  });

  it('selects every date on file', () => {
    open();
    component.clearSelection();
    component.selectAll();
    expect(component.selectedCount).toBe(3);
  });

  // ----------------------------------------------------------
  // What the comparison says
  // ----------------------------------------------------------

  it('shows each selected date against its own reading', () => {
    open();
    const rows = component.compareGroups[0].rows;
    expect(rows.map((r) => [r.resultDate.slice(0, 10), r.value, r.flag])).toEqual([
      ['2026-11-25', '13.8', 'Normal'],
      ['2026-10-10', '13.4', 'Normal'],
      ['2026-08-15', '11.8', 'Low'],
    ]);
  });

  it('keeps the comparison newest first however the dates were ticked', () => {
    open();
    component.clearSelection();
    component.toggle(105); // oldest first
    component.toggle(301);
    expect(component.compareGroups[0].rows.map((r) => r.orderId)).toEqual([301, 105]);
  });

  it('trends numeric readings against the next-older one shown', () => {
    open();
    const rows = component.compareGroups[0].rows;
    expect(rows[0].delta).toBe(0.4); // 13.8 from 13.4
    expect(rows[1].delta).toBe(1.6); // 13.4 from 11.8
    expect(rows[2].delta).toBeNull(); // nothing older is being compared
  });

  it('retrends when a middle date is dropped', () => {
    open();
    component.toggle(202);
    const rows = component.compareGroups[0].rows;
    expect(rows.map((r) => r.orderId)).toEqual([301, 105]);
    expect(rows[0].delta).toBe(2); // 13.8 straight from 11.8
  });

  it('leaves non-numeric readings untrended and shown as written', () => {
    api.response = history({
      parameters: [{ id: 11, name: 'Urine Protein', unit: '', referenceRange: 'Negative' }],
      entries: [
        run('2026-11-25', 301, 'Trace', 'Normal', null),
        run('2026-10-10', 202, 'Negative', 'Normal', null),
      ],
    });
    open();

    const rows = component.compareGroups[0].rows;
    expect(rows.map((r) => r.value)).toEqual(['Trace', 'Negative']);
    expect(rows.every((r) => r.delta === null)).toBe(true);
  });

  it('does not trend a number against a word', () => {
    api.response = history({
      entries: [run('2026-11-25', 301, '13.8', 'Normal', 13.8), run('2026-10-10', 202, 'Hemolysed', '', null)],
    });
    open();
    expect(component.compareGroups[0].rows[0].delta).toBeNull();
  });

  it('marks an empty reading rather than reading it as a zero', () => {
    api.response = history({ entries: [run('2026-11-25', 301, '', '', null)] });
    open();
    expect(component.valueLabel(component.compareGroups[0].rows[0].value)).toBe('—');
    expect(component.flagPill('')).toContain('pill--neutral');
  });

  it('flags high and low readings with the console status colours', () => {
    expect(component.flagPill('High')).toContain('pill--danger');
    expect(component.flagPill('Low')).toContain('pill--info');
    expect(component.flagPill('Normal')).toContain('pill--success');
    expect(component.isAbnormalFlag('Low')).toBe(true);
    expect(component.isAbnormalFlag('Normal')).toBe(false);
  });

  // ----------------------------------------------------------
  // Studies that are read rather than measured
  // ----------------------------------------------------------

  it('compares narrative studies as write-ups', () => {
    api.response = history({
      testName: 'Pelvic Ultrasound',
      resultKind: 'narrative',
      parameters: [],
      entries: [
        { ...run('2026-11-25', 301, '', '', null), narrativeFindings: 'Normal study.', values: [] },
        { ...run('2026-05-01', 150, '', '', null), narrativeFindings: 'Small cyst noted.', values: [] },
      ],
    });
    open();

    expect(component.compareGroups).toEqual([]);
    expect(component.narrativeRows.map((r) => r.findings)).toEqual(['Normal study.', 'Small cyst noted.']);
  });

  // ----------------------------------------------------------
  // Nothing there, and nothing coming back
  // ----------------------------------------------------------

  it('handles a test with no history at all', () => {
    api.response = history({ entries: [] });
    open();
    expect(component.entryCount).toBe(0);
    expect(component.selectedCount).toBe(0);
    expect(component.compareGroups[0].rows).toEqual([]);
    expect(component.errorMessage).toBe('');
  });

  it('reports a failed call instead of showing an empty comparison as fact', () => {
    api.shouldFail = true;
    open();
    expect(component.errorMessage).toBeTruthy();
    expect(component.isLoading).toBe(false);
    expect(component.history).toBeNull();
  });

  // ----------------------------------------------------------
  // Keeping a long history manageable
  // ----------------------------------------------------------

  it('shows a page of dates and the rest on request', () => {
    const many = Array.from({ length: 20 }, (_, i) =>
      run(`2026-${String(12 - (i % 12)).padStart(2, '0')}-01`, 900 - i, `${13 + i / 10}`, 'Normal', 13 + i / 10)
    );
    api.response = history({ entries: many });
    open();

    expect(component.visibleEntries.length).toBe(component.datePageSize);
    expect(component.hiddenDateCount).toBe(20 - component.datePageSize);

    component.toggleAllDates();
    expect(component.visibleEntries.length).toBe(20);
    expect(component.hiddenDateCount).toBe(0);
  });

  it('can still compare a date that is not in the visible page', () => {
    const many = Array.from({ length: 12 }, (_, i) => run('2026-01-01', 500 - i, '13.0', 'Normal', 13));
    api.response = history({ entries: many });
    open();

    component.clearSelection();
    component.toggle(489); // the last one, beyond the first page
    expect(component.compareGroups[0].rows.map((r) => r.orderId)).toEqual([489]);
  });

  // ----------------------------------------------------------
  // Printing / saving as PDF
  // ----------------------------------------------------------

  // jsdom has no URL.createObjectURL, so it is stood in for. window.open is
  // left alone: under jsdom it returns nothing, which is the same shape as a
  // blocked pop-up, and the component is expected to survive that.
  describe('printing', () => {
    const originals = { create: URL.createObjectURL, revoke: URL.revokeObjectURL };

    beforeEach(() => {
      URL.createObjectURL = (() => 'blob:history-pdf') as typeof URL.createObjectURL;
      URL.revokeObjectURL = (() => undefined) as typeof URL.revokeObjectURL;
    });

    afterEach(() => {
      URL.createObjectURL = originals.create;
      URL.revokeObjectURL = originals.revoke;
    });

    it('prints only the dates that are ticked, for this patient and test', () => {
      open(42, 7);
      component.clearSelection();
      component.toggle(301);
      component.toggle(105);
      component.printSelected();

      expect(api.blobCalls).toEqual(['patients/42/labs/7/history/pdf?orderIds=301,105']);
      expect(component.isPrinting).toBe(false);
    });

    it('prints every ticked date when all are selected', () => {
      open();
      component.selectAll();
      component.printSelected();
      expect(api.blobCalls[0]).toContain('orderIds=301,202,105');
    });

    it('does nothing with no dates ticked', () => {
      open();
      component.clearSelection();
      component.printSelected();
      expect(api.blobCalls).toEqual([]);
    });

    it('reports a failed printout instead of leaving the button spinning', () => {
      open();
      api.blobShouldFail = true;
      component.printSelected();
      expect(component.isPrinting).toBe(false);
      expect(toast.errors.some((m) => m.includes('printout'))).toBe(true);
    });
  });

  it('emits on close without touching the selection', () => {
    open();
    let closed = false;
    component.closed.subscribe(() => (closed = true));
    component.close();
    expect(closed).toBe(true);
  });
});
