import {
  ChangeDetectorRef, Component, EventEmitter, Input, OnChanges, Output, SimpleChanges,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { ApiService } from '../../services/api';
import { ToastService } from '../../services/toast';
import { IconComponent } from '../icon/icon';

/** One parameter's reading on one past run of the test. */
export interface LabHistoryValue {
  parameterId: number;
  parameterName: string;
  unit: string;
  referenceRange: string;
  value: string;
  /** Normal | High | Low, or blank where nothing was entered. */
  flag: string;
  /**
   * Where this reading sits against its own reference range — High, Low, or
   * blank when it is in range or there was no range to judge it by. Worked out
   * on the server (PatientChartController.RangeStatusFor) so the figure on
   * screen and the one in the printed sheet are marked by the same rule.
   */
  rangeStatus: string;
  /** Null for readings that are not numbers — "trace", "not detected". */
  numericValue: number | null;
  remarks: string;
}

/** One past run of the test: the order, when it was read, and what it said. */
export interface LabHistoryRun {
  orderId: number;
  orderCode: string;
  visitCode: string;
  resultDate: string;
  status: string;
  stage: string;
  isAbnormal: boolean;
  resultedBy: string;
  narrativeFindings: string;
  values: LabHistoryValue[];
}

export interface LabHistoryParameter {
  id: number;
  name: string;
  unit: string;
  referenceRange: string;
}

/** What the API returns for one patient's runs of one test. */
export interface LabTestHistory {
  testId: number;
  testCode: string;
  testName: string;
  department: string;
  categoryName: string;
  specimen: string;
  resultKind: 'parameters' | 'narrative';
  parameters: LabHistoryParameter[];
  entries: LabHistoryRun[];
}

/** One selected date, as a column of the comparison. */
export interface CompareColumn {
  orderId: number;
  orderCode: string;
  resultDate: string;
  isAbnormal: boolean;
}

/** One parameter's reading on one selected date. */
export interface CompareCell {
  orderId: number;
  value: string;
  /** Normal | High | Low, or blank where nothing was entered. */
  flag: string;
  /** High or Low against this parameter's own range; blank otherwise. */
  rangeStatus: string;
  /** Null for readings that are not numbers — "trace", "not detected". */
  numericValue: number | null;
}

/**
 * One line of the comparison: a parameter, and what each selected date said of
 * it. `cells` runs in step with `compareColumns`, position for position.
 */
export interface CompareRow {
  parameterId: number;
  name: string;
  unit: string;
  referenceRange: string;
  cells: CompareCell[];
}

/** A selected date's write-up, for studies that are read rather than measured. */
export interface NarrativeRow {
  orderId: number;
  orderCode: string;
  resultDate: string;
  isAbnormal: boolean;
  findings: string;
  resultedBy: string;
}

/**
 * One test's history for one patient, as a sheet that compares the dates the
 * reader picks.
 *
 * The comparison is a grid: a parameter to a row, a picked date to a column.
 * That is how a clinician reads history — along the row, watching one figure
 * move — and it is why the dates run across rather than down. A panel of a
 * dozen parameters is then one table to scan instead of a dozen stacked ones.
 *
 * It asks for the history itself rather than taking it as an input, because
 * both halves of the key — patient and test — are what the server scopes the
 * query by, and routing the call through here keeps them together.
 */
@Component({
  selector: 'app-lab-history',
  standalone: true,
  imports: [CommonModule, IconComponent],
  templateUrl: './lab-history.html',
  styleUrl: './lab-history.scss',
})
export class LabHistoryComponent implements OnChanges {
  @Input() open = false;
  @Input() patientId: number | null = null;
  @Input() labTestId: number | null = null;
  /** Shown in the title while the history is still loading. */
  @Input() testName = '';

  @Output() closed = new EventEmitter<void>();

  history: LabTestHistory | null = null;
  isLoading = false;
  errorMessage = '';

  /** Order ids of the dates being compared. */
  selected = new Set<number>();

  /**
   * The date list is long for a test somebody has run monthly for years, so it
   * opens at a readable length and grows on request.
   */
  readonly datePageSize = 8;
  showAllDates = false;

  /**
   * Rebuilt on load and on every selection change. Held as fields rather than
   * computed in getters: under zoneless change detection a getter that built a
   * fresh array each pass would hand *ngFor new identities forever.
   */
  visibleEntries: LabHistoryRun[] = [];
  compareColumns: CompareColumn[] = [];
  compareRows: CompareRow[] = [];
  narrativeRows: NarrativeRow[] = [];

  /** True while the printable sheet is being generated server-side. */
  isPrinting = false;

  constructor(
    private api: ApiService,
    private toast: ToastService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnChanges(changes: SimpleChanges): void {
    const opened = changes['open'] && this.open;
    const retargeted = changes['labTestId'] || changes['patientId'];
    if (this.open && (opened || retargeted)) this.load();
  }

  // ----------------------------------------------------------
  // Loading
  // ----------------------------------------------------------

  load(): void {
    // Whatever was on screen belonged to the last test asked about. Clearing
    // first means a slow or failed call can never leave another test's — or
    // another patient's — readings under this one's title.
    this.history = null;
    this.selected.clear();
    this.showAllDates = false;
    this.errorMessage = '';
    this.rebuild();

    if (this.patientId == null || this.labTestId == null) return;

    const patientId = this.patientId;
    const labTestId = this.labTestId;
    this.isLoading = true;

    this.api
      .get<LabTestHistory>(`patients/${patientId}/labs/${labTestId}/history`)
      .subscribe({
        next: (history) => {
          // A reply that arrived after the reader moved on belongs to nothing
          // on screen, so it is dropped rather than drawn.
          if (this.patientId !== patientId || this.labTestId !== labTestId) return;
          this.history = history;
          // Opening on the latest few readings makes the sheet useful before
          // anything is ticked, which is what people come here to see.
          history.entries.slice(0, 3).forEach((entry) => this.selected.add(entry.orderId));
          this.isLoading = false;
          this.rebuild();
          this.cdr.markForCheck();
        },
        error: () => {
          this.errorMessage = 'This test history could not be loaded.';
          this.isLoading = false;
          this.rebuild();
          this.cdr.markForCheck();
        },
      });
  }

  close(): void {
    this.closed.emit();
  }

  // ----------------------------------------------------------
  // Printing
  // ----------------------------------------------------------

  /**
   * Opens the comparison as a PDF on the clinic letterhead, built server-side
   * like every other sheet the clinic hands out, so a printed history matches
   * the result sheets it will be filed with.
   *
   * Opening the PDF rather than calling window.print() is deliberate: the
   * viewer's own dialog offers both Print and Save as PDF, which is what people
   * actually want from a history — one to hand over, one to keep.
   *
   * Only the ticked dates are printed; what prints is what you are comparing.
   * Fetched as a blob so the request carries the bearer token — a plain link to
   * the endpoint would be unauthenticated and come back 401.
   */
  printSelected(): void {
    if (this.patientId == null || this.labTestId == null || this.selected.size === 0) return;

    this.isPrinting = true;
    this.cdr.markForCheck();

    const ids = (this.history?.entries ?? [])
      .filter((entry) => this.selected.has(entry.orderId))
      .map((entry) => entry.orderId)
      .join(',');

    this.api
      .getBlob(`patients/${this.patientId}/labs/${this.labTestId}/history/pdf?orderIds=${ids}`)
      .subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          if (!window.open(url, '_blank')) this.toast.error('Allow pop-ups to open the printout.');
          // Give the new tab time to load before releasing the object URL.
          setTimeout(() => URL.revokeObjectURL(url), 60_000);
          this.isPrinting = false;
          this.cdr.markForCheck();
        },
        error: () => {
          this.toast.error('Could not prepare the printout. Please try again.');
          this.isPrinting = false;
          this.cdr.markForCheck();
        },
      });
  }

  // ----------------------------------------------------------
  // Picking dates
  // ----------------------------------------------------------

  isSelected(orderId: number): boolean {
    return this.selected.has(orderId);
  }

  toggle(orderId: number): void {
    if (this.selected.has(orderId)) this.selected.delete(orderId);
    else this.selected.add(orderId);
    this.rebuild();
  }

  selectAll(): void {
    (this.history?.entries ?? []).forEach((entry) => this.selected.add(entry.orderId));
    this.rebuild();
  }

  clearSelection(): void {
    this.selected.clear();
    this.rebuild();
  }

  toggleAllDates(): void {
    this.showAllDates = !this.showAllDates;
    this.rebuild();
  }

  get entryCount(): number {
    return this.history?.entries.length ?? 0;
  }

  get selectedCount(): number {
    return this.selected.size;
  }

  get hiddenDateCount(): number {
    return Math.max(0, this.entryCount - this.visibleEntries.length);
  }

  // ----------------------------------------------------------
  // Building the comparison
  // ----------------------------------------------------------

  /**
   * Rebuilds the date list and the comparison from the current selection.
   *
   * Entries arrive newest first and that order is kept, so the leftmost column
   * is the latest reading and the row reads backwards in time from there. The
   * cells of every row are built from the same picked list, which is what
   * keeps each one under its own date.
   */
  private rebuild(): void {
    const entries = this.history?.entries ?? [];
    this.visibleEntries = this.showAllDates ? entries : entries.slice(0, this.datePageSize);

    const picked = entries.filter((entry) => this.selected.has(entry.orderId));

    this.narrativeRows = picked.map((entry) => ({
      orderId: entry.orderId,
      orderCode: entry.orderCode,
      resultDate: entry.resultDate,
      isAbnormal: entry.isAbnormal,
      findings: entry.narrativeFindings,
      resultedBy: entry.resultedBy,
    }));

    this.compareColumns = picked.map((entry) => ({
      orderId: entry.orderId,
      orderCode: entry.orderCode,
      resultDate: entry.resultDate,
      isAbnormal: entry.isAbnormal,
    }));

    this.compareRows = (this.history?.parameters ?? []).map((parameter) => ({
      parameterId: parameter.id,
      name: parameter.name,
      unit: parameter.unit,
      referenceRange: parameter.referenceRange,
      cells: picked.map((entry) => {
        const reading = entry.values.find((v) => v.parameterId === parameter.id);
        return {
          orderId: entry.orderId,
          value: reading?.value ?? '',
          flag: reading?.flag ?? '',
          rangeStatus: reading?.rangeStatus ?? '',
          numericValue: reading?.numericValue ?? null,
        };
      }),
    }));
  }

  // ----------------------------------------------------------
  // Presentation
  // ----------------------------------------------------------

  /** The console's own status colours, so a flag reads the same everywhere. */
  flagPill(flag: string): string {
    switch (flag) {
      case 'High':
        return 'pill pill--danger';
      case 'Low':
        return 'pill pill--info';
      case 'Normal':
        return 'pill pill--success';
      case 'Abnormal':
        return 'pill pill--danger';
      default:
        return 'pill pill--neutral';
    }
  }

  flagLabel(flag: string): string {
    return flag || 'Recorded';
  }

  isAbnormalFlag(flag: string): boolean {
    return flag === 'High' || flag === 'Low' || flag === 'Abnormal';
  }

  /**
   * The arrow beside a reading: up where it is above its reference range, down
   * where it is below. Nothing at all when it is in range, when the reading is
   * not a number, or when the parameter has no usable bounds — a mark nobody
   * can justify is worse than none.
   *
   * It says nothing about any other date. The server decides this from the
   * range alone (PatientChartController.RangeStatusFor); the component only
   * draws what it is told.
   */
  rangeMark(rangeStatus: string): string {
    if (rangeStatus === 'High') return '↑';
    if (rangeStatus === 'Low') return '↓';
    return '';
  }

  rangeMarkClass(rangeStatus: string): string {
    return rangeStatus === 'Low' ? 'range-mark range-mark--low' : 'range-mark range-mark--high';
  }

  /** Spoken aloud, where an arrow on its own would not be. */
  rangeMarkLabel(rangeStatus: string): string {
    if (rangeStatus === 'High') return 'Above reference range';
    if (rangeStatus === 'Low') return 'Below reference range';
    return '';
  }

  /** Blank cells say so rather than leaving a gap that reads as a zero. */
  valueLabel(value: string): string {
    return value.trim() === '' ? '—' : value;
  }
}
