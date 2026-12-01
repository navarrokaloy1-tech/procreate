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

/** One line of the comparison table: this parameter, on this date. */
export interface CompareRow {
  orderId: number;
  orderCode: string;
  resultDate: string;
  value: string;
  unit: string;
  referenceRange: string;
  flag: string;
  numericValue: number | null;
  /**
   * Against the next-older selected date, where both readings are numbers.
   * Null on the oldest row and wherever either side is text.
   */
  delta: number | null;
}

/** A parameter and the selected dates' readings of it, newest first. */
export interface CompareGroup {
  parameterId: number;
  name: string;
  unit: string;
  referenceRange: string;
  rows: CompareRow[];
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
 * The comparison is grouped by parameter rather than by date: a test with one
 * parameter then reads as the plain Date / Result / Range / Status table
 * people expect, and a panel with a dozen of them still lines each parameter's
 * readings up in a column you can run your eye down, which is the whole point
 * of looking at history.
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
  compareGroups: CompareGroup[] = [];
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
   * Entries arrive newest first and that order is kept throughout, so a
   * parameter's rows read down the page from the most recent reading and each
   * row's difference is measured against the one below it.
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

    this.compareGroups = (this.history?.parameters ?? []).map((parameter) => {
      const rows: CompareRow[] = picked.map((entry) => {
        const reading = entry.values.find((v) => v.parameterId === parameter.id);
        return {
          orderId: entry.orderId,
          orderCode: entry.orderCode,
          resultDate: entry.resultDate,
          value: reading?.value ?? '',
          unit: reading?.unit ?? parameter.unit,
          referenceRange: reading?.referenceRange || parameter.referenceRange,
          flag: reading?.flag ?? '',
          numericValue: reading?.numericValue ?? null,
          delta: null,
        };
      });

      // Only numbers move. A row whose neighbour is "trace" or blank keeps a
      // null difference rather than being given a misleading zero.
      for (let i = 0; i < rows.length - 1; i++) {
        const now = rows[i].numericValue;
        const before = rows[i + 1].numericValue;
        if (now !== null && before !== null) rows[i].delta = this.round(now - before);
      }

      return {
        parameterId: parameter.id,
        name: parameter.name,
        unit: parameter.unit,
        referenceRange: parameter.referenceRange,
        rows,
      };
    });
  }

  /** Two decimals is as fine as any of these readings are reported. */
  private round(value: number): number {
    return Math.round(value * 100) / 100;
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

  /** Signed, so a rise and a fall read differently at a glance. */
  deltaLabel(delta: number | null): string {
    if (delta === null) return '';
    if (delta === 0) return 'no change';
    return `${delta > 0 ? '+' : ''}${delta}`;
  }

  deltaClass(delta: number | null): string {
    if (delta === null || delta === 0) return 'delta delta--flat';
    return delta > 0 ? 'delta delta--up' : 'delta delta--down';
  }

  /** Blank cells say so rather than leaving a gap that reads as a zero. */
  valueLabel(value: string): string {
    return value.trim() === '' ? '—' : value;
  }
}
