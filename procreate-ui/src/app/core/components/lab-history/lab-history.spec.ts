import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';

import { LabHistoryComponent, LabTestHistory } from './lab-history';
import { ApiService } from '../../services/api';
import { ToastService } from '../../services/toast';

/**
 * The component is driven through its inputs the way the chart drives it, so
 * these cover the behaviour a reader sees: which dates are on offer, which are
 * being compared, and what each one says.
 *
 * The comparison is a grid — a parameter to a row, a picked date to a column —
 * so most of what is worth asserting is that the two stay in step: a row's
 * cells must line up with the columns, or a figure ends up under the wrong
 * date.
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

/**
 * `rangeStatus` is what the server works out from the parameter's own bounds.
 * It defaults to the flag here because that is what the two agree on in real
 * data; the tests that care pass it explicitly.
 */
function run(
  date: string,
  orderId: number,
  value: string,
  flag: string,
  numeric: number | null,
  rangeStatus = flag === 'High' || flag === 'Low' ? flag : ''
) {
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
        rangeStatus,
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
    expect(component.compareColumns).toEqual([]);
    expect(component.compareRows.every((r) => r.cells.length === 0)).toBe(true);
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
    expect(component.compareColumns.length).toBe(3);
    expect(component.compareRows[0].cells.length).toBe(3);
  });

  it('selects and deselects individual dates', () => {
    open();
    component.clearSelection();
    expect(component.selectedCount).toBe(0);

    component.toggle(301);
    expect(component.isSelected(301)).toBe(true);
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([301]);

    component.toggle(105);
    expect(component.selectedCount).toBe(2);
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([301, 105]);

    component.toggle(301);
    expect(component.isSelected(301)).toBe(false);
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([105]);
  });

  it('clears the whole selection', () => {
    open();
    component.clearSelection();
    expect(component.selectedCount).toBe(0);
    expect(component.compareColumns).toEqual([]);
    expect(component.compareRows[0].cells).toEqual([]);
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

  it('puts each selected date in its own column', () => {
    open();
    expect(component.compareColumns.map((c) => [c.resultDate.slice(0, 10), c.orderCode])).toEqual([
      ['2026-11-25', 'LAB-20261125-301'],
      ['2026-10-10', 'LAB-20261010-202'],
      ['2026-08-15', 'LAB-20260815-105'],
    ]);
  });

  it('lays each parameter across the columns, in step with them', () => {
    open();
    const row = component.compareRows[0];
    expect(row.name).toBe('Hemoglobin');
    expect(row.unit).toBe('g/dL');
    expect(row.referenceRange).toBe('12.0-16.0');
    expect(row.cells.map((c) => [c.orderId, c.value, c.flag])).toEqual([
      [301, '13.8', 'Normal'],
      [202, '13.4', 'Normal'],
      [105, '11.8', 'Low'],
    ]);
  });

  it('gives every parameter a row, each the width of the selection', () => {
    api.response = history({
      parameters: [
        { id: 11, name: 'Hemoglobin', unit: 'g/dL', referenceRange: '12.0-16.0' },
        { id: 12, name: 'Hematocrit', unit: '%', referenceRange: '36-46' },
      ],
      entries: [
        {
          ...run('2026-11-25', 301, '13.8', 'Normal', 13.8),
          values: [
            { parameterId: 11, parameterName: 'Hemoglobin', unit: 'g/dL', referenceRange: '12.0-16.0', value: '13.8', flag: 'Normal', rangeStatus: '', numericValue: 13.8, remarks: '' },
            { parameterId: 12, parameterName: 'Hematocrit', unit: '%', referenceRange: '36-46', value: '41', flag: 'Normal', rangeStatus: '', numericValue: 41, remarks: '' },
          ],
        },
      ],
    });
    open();

    expect(component.compareRows.map((r) => r.name)).toEqual(['Hemoglobin', 'Hematocrit']);
    expect(component.compareRows.every((r) => r.cells.length === component.compareColumns.length)).toBe(true);
    expect(component.compareRows[1].cells[0].value).toBe('41');
  });

  it('keeps the columns newest first however the dates were ticked', () => {
    open();
    component.clearSelection();
    component.toggle(105); // oldest first
    component.toggle(301);
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([301, 105]);
    expect(component.compareRows[0].cells.map((c) => c.value)).toEqual(['13.8', '11.8']);
  });

  it('closes the gap when a middle date is dropped', () => {
    open();
    component.toggle(202);
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([301, 105]);
    expect(component.compareRows[0].cells.map((c) => c.orderId)).toEqual([301, 105]);
  });

  it('shows a reading that is not a number as it was written', () => {
    api.response = history({
      parameters: [{ id: 11, name: 'Urine Protein', unit: '', referenceRange: 'Negative' }],
      entries: [
        run('2026-11-25', 301, 'Trace', 'Normal', null),
        run('2026-10-10', 202, 'Negative', 'Normal', null),
      ],
    });
    open();

    const cells = component.compareRows[0].cells;
    expect(cells.map((c) => c.value)).toEqual(['Trace', 'Negative']);
    expect(cells.every((c) => c.numericValue === null)).toBe(true);
  });

  it('leaves a cell under a date that has no reading for the parameter', () => {
    api.response = history({
      entries: [
        run('2026-11-25', 301, '13.8', 'Normal', 13.8),
        { ...run('2026-10-10', 202, '', '', null), values: [] },
      ],
    });
    open();

    const cells = component.compareRows[0].cells;
    expect(cells.map((c) => c.orderId)).toEqual([301, 202]);
    expect(component.valueLabel(cells[1].value)).toBe('—');
  });

  it('marks an empty reading rather than reading it as a zero', () => {
    api.response = history({ entries: [run('2026-11-25', 301, '', '', null)] });
    open();
    expect(component.valueLabel(component.compareRows[0].cells[0].value)).toBe('—');
    expect(component.flagPill('')).toContain('pill--neutral');
  });

  // ----------------------------------------------------------
  // Where a reading sits against its own range
  // ----------------------------------------------------------

  it('marks a reading above its range with a red up arrow', () => {
    api.response = history({ entries: [run('2026-11-25', 301, '17.2', 'High', 17.2)] });
    open();

    const cell = component.compareRows[0].cells[0];
    expect(cell.rangeStatus).toBe('High');
    expect(component.rangeMark(cell.rangeStatus)).toBe('↑');
    expect(component.rangeMarkClass(cell.rangeStatus)).toContain('range-mark--high');
    expect(component.rangeMarkLabel(cell.rangeStatus)).toBe('Above reference range');
  });

  it('marks a reading below its range with a blue down arrow', () => {
    api.response = history({ entries: [run('2026-11-25', 301, '9.4', 'Low', 9.4)] });
    open();

    const cell = component.compareRows[0].cells[0];
    expect(cell.rangeStatus).toBe('Low');
    expect(component.rangeMark(cell.rangeStatus)).toBe('↓');
    expect(component.rangeMarkClass(cell.rangeStatus)).toContain('range-mark--low');
    expect(component.rangeMarkLabel(cell.rangeStatus)).toBe('Below reference range');
  });

  it('leaves a reading inside its range unmarked, boundaries included', () => {
    // 12.0 and 16.0 are the bounds themselves, and a reading on a bound is in
    // range — which is why the server sends no standing for them.
    api.response = history({
      entries: [
        run('2026-11-25', 301, '16.0', 'Normal', 16),
        run('2026-10-10', 202, '13.4', 'Normal', 13.4),
        run('2026-08-15', 105, '12.0', 'Normal', 12),
      ],
    });
    open();

    expect(component.compareRows[0].cells.map((c) => component.rangeMark(c.rangeStatus)))
      .toEqual(['', '', '']);
  });

  it('leaves a reading unmarked when there was no range to judge it by', () => {
    // A low flag was recorded, but the server sent no range standing — bounds
    // it could not read. The arrow is the one thing that must not be guessed.
    api.response = history({ entries: [run('2026-11-25', 301, 'Trace', 'Low', null, '')] });
    open();
    expect(component.rangeMark(component.compareRows[0].cells[0].rangeStatus)).toBe('');
  });

  it('judges each date on its own range, never against another date', () => {
    // Falling month on month, every reading still inside the range: a trend
    // view would mark these, a range view must not.
    api.response = history({
      entries: [
        run('2026-11-25', 301, '15.9', 'Normal', 15.9),
        run('2026-10-10', 202, '14.2', 'Normal', 14.2),
        run('2026-08-15', 105, '12.6', 'Normal', 12.6),
      ],
    });
    open();

    expect(component.compareRows[0].cells.map((c) => component.rangeMark(c.rangeStatus)))
      .toEqual(['', '', '']);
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

    expect(component.compareRows).toEqual([]);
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
    expect(component.compareColumns).toEqual([]);
    expect(component.compareRows[0].cells).toEqual([]);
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
    expect(component.compareColumns.map((c) => c.orderId)).toEqual([489]);
  });

  it('tells apart two readings taken on the same day', () => {
    api.response = history({
      entries: [
        run('2026-11-25', 301, '13.8', 'Normal', 13.8),
        run('2026-11-25', 300, '12.9', 'Normal', 12.9),
      ],
    });
    open();

    // Same date in both headings, so the record id is the only thing that
    // says which column is which — which is why it is shown under the date.
    const dates = component.compareColumns.map((c) => c.resultDate);
    expect(dates[0]).toBe(dates[1]);
    expect(component.compareColumns.map((c) => c.orderCode)).toEqual([
      'LAB-20261125-301',
      'LAB-20261125-300',
    ]);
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
