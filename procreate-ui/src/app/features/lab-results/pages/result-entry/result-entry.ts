import { Component, OnDestroy, OnInit, ChangeDetectorRef } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';
import { AuthService, ROLES } from '../../../../core/services/auth';
import { ToastService } from '../../../../core/services/toast';

export interface ResultParameter {
  id: number;
  parameterName: string;
  /**
   * The heading this reading is filed under within its test, set on the
   * service. Blank leaves it in the run it is in.
   */
  displayCategory: string;
  /**
   * The readings offered for it. Suggestions, not a closed set — the field
   * still takes anything typed over them.
   */
  options: string[];
  unit: string;
  referenceRangeMin: number | null;
  referenceRangeMax: number | null;
  referenceRangeText: string;
  value: string;
  flag: string;
}

/** A run of readings printed under one heading. */
export interface ParameterGroup {
  category: string;
  parameters: ResultParameter[];
}

export interface OrderPatient {
  id: number;
  patientCode: string;
  /** "Dela Cruz, Juan" - the listing form, as everywhere in Diagnostics. */
  name: string;
  firstName: string;
  lastName: string;
  gender: string;
  dateOfBirth: string;
  age: number;
}

/** One image already filed against the order. The bytes stay on the server. */
export interface OrderImage {
  id: number;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  caption: string;
  uploadedBy: string;
  uploadedAt: string;
}

/** An image chosen but not yet sent, with an object URL for its preview. */
export interface StagedImage {
  file: File;
  url: string;
}

export interface LabOrderDetail {
  id: number;
  orderCode: string;
  visitCode: string;
  patientName: string;
  patient: OrderPatient;
  testName: string;
  testCode: string;
  department: string;
  categoryName: string;
  specimen: string;
  method: string;
  status: string;
  stage: string;
  specimenBarcode: string;
  narrativeFindings: string;
  bodyPartExamined: string;
  clinicalData: string;
  impressions: string;
  reportRemarks: string;
  isAbnormal: boolean;
  resultedBy: string;
  requestedBy: string;
  orderedDate: string;
  collectedAt: string | null;
  processedAt: string | null;
  releasedAt: string | null;
  chargedAmount: number;
  /**
   * This test's own standing, with the visit's alongside it. The gate reads
   * the test: a patient who has paid for their CBC gets it even while the
   * ultrasound on the same visit is still owed for.
   */
  payment: {
    charged: number;
    paid: number;
    balance: number;
    settled: boolean;
    visit: {
      status: string;
      total: number;
      paid: number;
      credit: number;
      balance: number;
      settled: boolean;
    };
  };
  /** 'parameters' for measured tests, 'narrative' for studies that are read. */
  resultKind: string;
  /** Whether this study files images - Imaging, Heart Station, IUI, Semen Analysis. */
  allowsImages: boolean;
  images: OrderImage[];
  parameters: ResultParameter[];
}

@Component({
  selector: 'app-result-entry',
  standalone: false,
  templateUrl: './result-entry.html',
  styleUrl: './result-entry.scss',
})
export class ResultEntry implements OnInit, OnDestroy {
  orderId!: number;
  order: LabOrderDetail | null = null;
  isLoading = true;
  isSaving = false;
  isReleasing = false;
  errorMessage = '';

  resultValues: { [parameterId: number]: string } = {};
  remarks = '';

  /** Free-text write-up, for studies with no measurable parameters. */
  narrativeFindings = '';

  /**
   * The rest of a radiology report. A measured test leaves them blank; a read
   * study fills them, and they are what the printed sheet lays out around the
   * findings. Kept apart from `remarks`, which annotates the saving of this
   * reading rather than the report the patient is handed.
   */
  bodyPartExamined = '';
  clinicalData = '';
  impressions = '';
  reportRemarks = '';

  isAbnormal = false;

  /** Set while the print sheet is rendered. */
  isPrinting = false;

  // --- Images filed against this order ----------------------------------

  /** What is already on the order, from the server. */
  images: OrderImage[] = [];

  /**
   * Images picked but not yet sent. They go up when the reading is saved,
   * so a reading that is abandoned leaves no files behind - and so an
   * upload cannot half-happen against a result nobody saved.
   */
  stagedImages: StagedImage[] = [];

  /** How far through a multi-image upload we are, for the button label. */
  imageProgress = '';
  imageError = '';

  /** What the picker takes, kept in step with the API's LabImaging. */
  readonly acceptedImageTypes = 'image/jpeg,image/png,.jpg,.jpeg,.png';
  readonly maxImageMb = 10;
  private readonly maxImageBytes = this.maxImageMb * 1024 * 1024;

  /**
   * Object URLs for the images already on the order, by id. The endpoint
   * needs the bearer token, which a plain <img src> cannot send, so each one
   * is fetched through the API client and held as a blob URL.
   */
  private imagePreviews = new Map<number, string>();

  /** The image open in the lightbox, or null when it is shut. */
  viewingImage: OrderImage | null = null;

  constructor(
    private apiService: ApiService,
    private auth: AuthService,
    private route: ActivatedRoute,
    private router: Router,
    private cdr: ChangeDetectorRef,
    private confirm: ConfirmService,
    private toast: ToastService
  ) {}

  ngOnInit(): void {
    this.orderId = Number(this.route.snapshot.paramMap.get('id'));
    this.loadOrder();
  }

  loadOrder(): void {
    this.isLoading = true;
    this.apiService.get<LabOrderDetail>('lab/orders/' + this.orderId).subscribe({
      next: (order) => {
        this.order = order;
        this.resultValues = {};
        (order.parameters ?? []).forEach((param) => {
          this.resultValues[param.id] = param.value || '';
        });
        this.narrativeFindings = order.narrativeFindings || '';
        this.bodyPartExamined = order.bodyPartExamined || '';
        this.clinicalData = order.clinicalData || '';
        this.impressions = order.impressions || '';
        this.reportRemarks = order.reportRemarks || '';
        this.isAbnormal = !!order.isAbnormal;
        // Re-reading the order never clears what is already filed: images
        // live in their own rows and survive every edit of the reading.
        this.images = order.images ?? [];
        this.loadImagePreviews();
        this.isLoading = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.errorMessage = 'This order could not be found.';
        this.isLoading = false;
        this.cdr.markForCheck();
      },
    });
  }

  // ----------------------------------------------------------
  // Reading and releasing
  // ----------------------------------------------------------

  get isNarrative(): boolean {
    return this.order?.resultKind === 'narrative';
  }

  /** A released result is a signed record, so it stops being editable. */
  get isReadOnly(): boolean {
    return this.order?.status === 'Released';
  }

  /**
   * Releasing is the one action that completes an order, in every
   * department. Saving a reading never does - in the laboratory the order
   * stays In Progress until somebody releases it, and elsewhere it waits to
   * be read - so this is keyed on the stored status rather than the stage.
   */
  get canRelease(): boolean {
    return this.order?.status === 'Resulted';
  }

  /** What this test still owes, or zero when it is paid for. */
  get balance(): number {
    const balance = this.order?.payment?.balance ?? 0;
    return balance > 0 ? balance : 0;
  }

  /** Whether this test has been paid for in full. */
  get isSettled(): boolean {
    return this.order?.payment?.settled !== false;
  }

  /** What the whole visit still owes, across every test on it. */
  get visitBalance(): number {
    const balance = this.order?.payment?.visit?.balance ?? 0;
    return balance > 0 ? balance : 0;
  }

  /**
   * Whether this test is paid for while the visit it sits on is not - worth
   * saying out loud, because the sheet about to be handed over is settled
   * even though the patient still owes the clinic money.
   */
  get visitOwesMore(): boolean {
    return this.isSettled && this.visitBalance > 0;
  }

  /**
   * Whether releasing would mean waiving the balance. Only an administrator
   * may, and the API checks the same thing - this decides what the dialog
   * asks for, not what is allowed.
   */
  get wouldWaive(): boolean {
    return this.canRelease && !this.isSettled;
  }

  get canWaive(): boolean {
    return this.auth.is(ROLES.admin);
  }

  /**
   * Whether this reading can be released at all from here.
   *
   * An unpaid test is not releasable by anyone but an administrator, and the
   * API refuses it either way. The button used to stay live and fail on the
   * click with a toast, which reads as a fault in the system rather than as
   * the rule it is - so it is simply not clickable, and the reason is printed
   * beside it.
   */
  get releaseBlocked(): boolean {
    return this.wouldWaive && !this.canWaive;
  }

  /**
   * Whether the official sheet can be printed.
   *
   * Release is where the money is checked, but an administrator may waive it.
   * The waiver covers a clinician reading the result; it does not cover
   * handing the patient the printed sheet, so the money is checked again
   * here. The API refuses it too.
   */
  get printBlocked(): boolean {
    return !this.isSettled;
  }

  get printBlockedReason(): string {
    if (!this.order?.releasedAt) {
      return 'Release the result first — the sheet is the released copy.';
    }
    return (
      `This test still owes ${this.peso(this.balance)}. ` +
      'Take the payment at the cashier before printing the sheet.'
    );
  }

  /** Whether this study files images at all. */
  get allowsImages(): boolean {
    return !!this.order?.allowsImages;
  }

  /** Images can be added until the result is signed off. */
  get canEditImages(): boolean {
    return this.allowsImages && !this.isReadOnly;
  }

  onValueChange(parameterId: number, value: string): void {
    this.resultValues[parameterId] = value;
  }

  saveResults(): void {
    if (!this.order || this.isReadOnly) return;

    if (this.isNarrative && !this.narrativeFindings.trim()) {
      window.alert('Enter the findings before saving.');
      return;
    }

    this.isSaving = true;

    const results = (this.order.parameters ?? []).map((param) => ({
      parameterId: param.id,
      value: this.resultValues[param.id] || '',
    }));

    const payload = {
      results,
      remarks: this.remarks,
      narrativeFindings: this.narrativeFindings,
      bodyPartExamined: this.bodyPartExamined,
      clinicalData: this.clinicalData,
      impressions: this.impressions,
      reportRemarks: this.reportRemarks,
      isAbnormal: this.isAbnormal,
      resultedBy: this.auth.currentUser?.fullName ?? '',
    };

    this.apiService
      .post<{ stage: string }>('lab/orders/' + this.orderId + '/results', payload)
      .subscribe({
        next: (saved) => {
          // Images can only hang on a saved reading, so they go after it.
          const finish = () => {
            this.isSaving = false;
            this.toast.success(
              saved?.stage === 'In Progress'
                ? 'Reading saved. The order stays In Progress until it is released.'
                : 'Results saved.');
            this.loadOrder();
            this.cdr.markForCheck();
          };

          if (this.stagedImages.length > 0) this.uploadStagedImages(finish);
          else finish();
        },
        // What was typed stays on the form, so a failed save costs nobody
        // their reading.
        error: (err) => {
          this.isSaving = false;
          this.toast.error(
            err?.error?.message ?? 'Failed to save the results. Please try again.');
          this.cdr.markForCheck();
        },
      });
  }

  // ----------------------------------------------------------
  // Images
  // ----------------------------------------------------------

  onImagesChosen(event: Event): void {
    const input = event.target as HTMLInputElement;
    const chosen = Array.from(input.files ?? []);
    this.imageError = '';

    for (const file of chosen) {
      if (!ResultEntry.isAcceptedImage(file)) {
        this.imageError = `${file.name} is not a JPG, JPEG or PNG image.`;
        continue;
      }
      if (file.size > this.maxImageBytes) {
        this.imageError = `${file.name} is larger than the ${this.maxImageMb} MB limit.`;
        continue;
      }
      this.stagedImages.push({ file, url: URL.createObjectURL(file) });
    }

    // Let the same file be picked again after being removed.
    input.value = '';
    this.cdr.markForCheck();
  }

  /** JPG/JPEG and PNG only, by declared type or by extension. */
  static isAcceptedImage(file: File): boolean {
    const type = (file.type ?? '').toLowerCase();
    if (type === 'image/jpeg' || type === 'image/jpg' || type === 'image/png') return true;
    return /\.(jpe?g|png)$/i.test(file.name ?? '');
  }

  /** Drops a staged image before it is ever sent. */
  removeStagedImage(index: number): void {
    const [gone] = this.stagedImages.splice(index, 1);
    if (gone?.url) URL.revokeObjectURL(gone.url);
    this.cdr.markForCheck();
  }

  private clearStagedImages(): void {
    for (const item of this.stagedImages) URL.revokeObjectURL(item.url);
    this.stagedImages = [];
  }

  /**
   * Sends the staged images one at a time, so a rejected one can say which
   * it was rather than failing the batch without a name. Those that got
   * through stay; the rest are left staged to try again.
   */
  private uploadStagedImages(done: () => void): void {
    const items = [...this.stagedImages];

    const next = (i: number): void => {
      if (i >= items.length) {
        this.clearStagedImages();
        this.imageProgress = '';
        done();
        return;
      }

      this.imageProgress = items.length > 1 ? `image ${i + 1} of ${items.length}` : '';
      this.cdr.markForCheck();

      // FormData goes through untouched - HttpClient sets the multipart
      // boundary itself, which it cannot do if a Content-Type is set for it.
      const form = new FormData();
      form.append('file', items[i].file);

      this.apiService
        .post<OrderImage>(`lab/orders/${this.orderId}/images`, form)
        .subscribe({
          next: () => next(i + 1),
          error: (err) => {
            this.isSaving = false;
            this.imageProgress = '';
            this.stagedImages = items.slice(i);
            this.imageError =
              (err?.error?.message ?? 'That image could not be uploaded.') +
              ` (${items[i].file.name})`;
            this.loadOrder();
            this.cdr.markForCheck();
          },
        });
    };

    next(0);
  }

  /** Fetches each saved image as a blob, so the page can show it. */
  private loadImagePreviews(): void {
    for (const image of this.images) {
      if (this.imagePreviews.has(image.id)) continue;

      this.apiService
        .getBlob(`lab/orders/${this.orderId}/images/${image.id}`)
        .subscribe({
          next: (blob) => {
            this.imagePreviews.set(image.id, URL.createObjectURL(blob));
            this.cdr.markForCheck();
          },
          // An image that will not come back simply has no thumbnail; the
          // row still names it, and the reading is not held up by it.
          error: () => {},
        });
    }
  }

  imageUrl(image: OrderImage): string {
    return this.imagePreviews.get(image.id) ?? '';
  }

  openImage(image: OrderImage): void {
    this.viewingImage = image;
  }

  closeImage(): void {
    this.viewingImage = null;
    this.cdr.markForCheck();
  }

  /**
   * Removing an image already on the order happens at once rather than on
   * save: it is a deliberate act of its own, and Back should not be able to
   * quietly bring it back.
   */
  async removeImage(image: OrderImage): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Remove image',
      message: `Remove ${image.fileName} from this study?`,
      detail: 'This cannot be undone.',
      confirmLabel: 'Remove',
      tone: 'danger',
    });
    if (!confirmed) return;

    this.apiService
      .delete<void>(`lab/orders/${this.orderId}/images/${image.id}`)
      .subscribe({
        next: () => {
          this.images = this.images.filter((i) => i.id !== image.id);
          const url = this.imagePreviews.get(image.id);
          if (url) URL.revokeObjectURL(url);
          this.imagePreviews.delete(image.id);
          if (this.viewingImage?.id === image.id) this.viewingImage = null;
          this.cdr.markForCheck();
        },
        error: (err) => {
          this.toast.error(
            err?.error?.message ?? 'That image could not be removed. Please try again.');
          this.cdr.markForCheck();
        },
      });
  }

  /** "243 KB" / "1.4 MB" - a size somebody can judge at a glance. */
  imageSize(bytes: number): string {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  ngOnDestroy(): void {
    this.clearStagedImages();
    for (const url of this.imagePreviews.values()) URL.revokeObjectURL(url);
    this.imagePreviews.clear();
  }

  async releaseResults(): Promise<void> {
    if (!this.order || !this.canRelease) return;

    let overrideReason = '';

    if (this.wouldWaive) {
      // Not an administrator: there is nothing to ask. Saying so here saves a
      // round trip, but the API refuses it either way.
      if (!this.canWaive) {
        this.toast.error(
          `This test still owes ${this.peso(this.balance)}. ` +
            'Take the payment at the cashier first.'
        );
        return;
      }

      const reason = await this.confirm.askWithReason({
        title: 'Release without payment',
        message: `This test still owes ${this.peso(this.balance)}.`,
        detail:
          'Releasing hands over the official result for work that has not been ' +
          'paid for. Your name and reason go on the record.',
        promptLabel: 'Why is this being released unpaid?',
        promptPlaceholder: 'e.g. HMO settles monthly, charity case',
        confirmLabel: 'Release unpaid',
        tone: 'danger',
      });
      if (reason === null) return;
      overrideReason = reason;
    } else {
      const confirmed = await this.confirm.ask({
        title: 'Release result',
        message: 'Release this result?',
        detail: 'It becomes part of the patient record and can no longer be edited.',
        confirmLabel: 'Release',
        tone: 'primary',
      });
      if (!confirmed) return;
    }

    this.isReleasing = true;
    this.cdr.markForCheck();
    this.apiService
      .post<void>('lab/orders/' + this.orderId + '/release', { overrideReason })
      .subscribe({
        next: () => {
          this.isReleasing = false;
          this.toast.success(
            overrideReason
              ? 'Result released, with the balance waived and recorded.'
              : 'Result released to the patient record.'
          );
          this.loadOrder();
          this.cdr.markForCheck();
        },
        error: (err) => {
          this.isReleasing = false;
          this.toast.error(
            err?.error?.message ?? 'Failed to release the result. Please try again.'
          );
          // The balance may be why it was refused, so take a fresh reading.
          this.loadOrder();
          this.cdr.markForCheck();
        },
      });
  }

  /** Pesos, for the messages that quote a balance. */
  peso(amount: number): string {
    return `PHP ${amount.toFixed(2)}`;
  }

  /**
   * Opens the clinic result sheet PDF — the same letterhead layout the emailed
   * and delivered copies use, generated server-side so every result sheet looks
   * identical. Fetched as a blob so the request carries the auth token.
   */
  print(): void {
    if (!this.order) return;
    if (!this.order.releasedAt || this.printBlocked) {
      this.toast.error(this.printBlockedReason);
      return;
    }
    this.isPrinting = true;
    this.cdr.markForCheck();

    this.apiService.getBlob(`lab/orders/${this.orderId}/result-sheet`).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const opened = window.open(url, '_blank');
        if (!opened) this.toast.error('Allow pop-ups to open the result sheet.');
        // Give the new tab time to load before releasing the object URL.
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
        this.isPrinting = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.isPrinting = false;
        this.toast.error('Could not generate the result sheet. Please try again.');
        this.cdr.markForCheck();
      },
    });
  }

  back(): void {
    this.router.navigate(['/app/lab-results']);
  }

  openPatient(): void {
    if (!this.order?.patient?.id) return;
    this.router.navigate(['/app/patients', this.order.patient.id]);
  }

  // ----------------------------------------------------------
  // Presentation
  // ----------------------------------------------------------

  /**
   * Flag for a value as typed, so the row reacts before saving. Blank and
   * non-numeric entries carry no flag — a range check cannot say anything
   * about "trace" or "not detected".
   */
  getFlag(param: ResultParameter): string {
    const value = this.resultValues[param.id];
    if (!value || value.trim() === '') return '';

    const numVal = parseFloat(value);
    if (isNaN(numVal)) return '';

    if (param.referenceRangeMin === null && param.referenceRangeMax === null) return '';

    if (param.referenceRangeMax !== null && numVal > param.referenceRangeMax) return 'H';
    if (param.referenceRangeMin !== null && numVal < param.referenceRangeMin) return 'L';
    return 'N';
  }

  flagClass(flag: string): string {
    switch (flag) {
      case 'H':
        return 'pill pill--danger';
      case 'L':
        return 'pill pill--info';
      case 'N':
        return 'pill pill--success';
      default:
        return 'pill';
    }
  }

  flagLabel(flag: string): string {
    switch (flag) {
      case 'H':
        return 'High';
      case 'L':
        return 'Low';
      case 'N':
        return 'Normal';
      default:
        return '—';
    }
  }

  stagePill(stage: string): string {
    switch (stage) {
      // The patient has not come in for this one yet.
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
      default:
        return 'pill';
    }
  }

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
   * The monogram, from the stored name parts rather than from the label:
   * splitting "Dela Cruz, Juan" on spaces would give the wrong letters.
   */
  initials(patient: OrderPatient | null | undefined): string {
    const first = (patient?.firstName ?? '').trim();
    const last = (patient?.lastName ?? '').trim();
    return `${last[0] ?? ''}${first[0] ?? ''}`.toUpperCase();
  }

  referenceRange(param: ResultParameter): string {
    if (param.referenceRangeText && param.referenceRangeText.trim()) {
      return param.referenceRangeText;
    }
    // Loose null checks on purpose, so a missing bound reads the same as an
    // explicit null. A strict one let an absent field through and the column
    // printed "undefined – undefined" at a parameter that simply has no range.
    if (param.referenceRangeMin != null && param.referenceRangeMax != null) {
      return param.referenceRangeMin + ' – ' + param.referenceRangeMax;
    }
    if (param.referenceRangeMin != null) return '≥ ' + param.referenceRangeMin;
    if (param.referenceRangeMax != null) return '≤ ' + param.referenceRangeMax;
    return '—';
  }

  // ----------------------------------------------------------
  // Grouping and suggested readings
  // ----------------------------------------------------------

  /**
   * The parameters in runs, under the headings the service gave them.
   *
   * Built by walking the list and starting a group where the heading changes,
   * rather than by collecting every parameter of a heading together. The
   * order the clinic put its parameters in is the order it reads them in —
   * macroscopic, then chemical, then microscopic — and regrouping would
   * silently reorder a sheet somebody laid out deliberately. It also means a
   * heading reused further down the list honestly appears twice, which is a
   * thing to notice and correct rather than to hide.
   *
   * A test with no headings comes back as one unnamed group, which the table
   * draws exactly as it always did.
   */
  get parameterGroups(): ParameterGroup[] {
    const groups: ParameterGroup[] = [];

    for (const param of this.order?.parameters ?? []) {
      const category = (param.displayCategory ?? '').trim();
      const current = groups[groups.length - 1];

      if (current && current.category === category) current.parameters.push(param);
      else groups.push({ category, parameters: [param] });
    }

    return groups;
  }

  /** The readings offered for a parameter; empty means type it freely. */
  optionsFor(param: ResultParameter): string[] {
    return param.options ?? [];
  }

  /** The datalist element a parameter's input points at, or null when it has none. */
  optionListId(param: ResultParameter): string | null {
    return this.optionsFor(param).length > 0 ? `result-options-${param.id}` : null;
  }
}
