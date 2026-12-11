import { ChangeDetectorRef } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { of, throwError } from 'rxjs';

import { LabOrderDetail, OrderImage, ResultEntry } from './result-entry';
import { ApiService } from '../../../../core/services/api';
import { AuthService } from '../../../../core/services/auth';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

/**
 * The reading page, driven through its own methods.
 *
 * Two things matter here beyond the arithmetic: a laboratory reading is
 * saved without finishing the order, and images already filed against a
 * study survive every re-save of the reading that sits beside them.
 */

class ApiStub {
  posts: { path: string; body: unknown }[] = [];
  deletes: string[] = [];

  order: LabOrderDetail | null = null;
  saveResponse: { stage: string } = { stage: 'In Progress' };
  uploadFails = false;

  /** Set to make the release endpoint refuse, the way the gate does. */
  releaseError: unknown = null;

  get<T>(_path: string) { return of(this.order as unknown as T); }

  getBlob(_path: string) { return of(new Blob([new Uint8Array([1, 2])])); }

  post<T>(path: string, body: unknown) {
    this.posts.push({ path, body });
    if (path.endsWith('/release') && this.releaseError) {
      return throwError(() => this.releaseError);
    }
    if (path.includes('/images')) {
      return this.uploadFails
        ? throwError(() => ({ error: { message: 'Only JPG, JPEG or PNG images can be uploaded.' } }))
        : of({ id: 9 } as unknown as T);
    }
    return of(this.saveResponse as unknown as T);
  }

  delete<T>(path: string) {
    this.deletes.push(path);
    return of(null as unknown as T);
  }
}

class ToastStub {
  successes: string[] = [];
  errors: string[] = [];
  success(message: string) { this.successes.push(message); }
  error(message: string) { this.errors.push(message); }
  info(_: string) {}
}

class ConfirmStub {
  answer = true;

  /** What askWithReason answers with. null stands for backing out. */
  reason: string | null = 'HMO settles monthly';

  asked: unknown[] = [];
  askedWithReason: unknown[] = [];

  async ask(options: unknown) {
    this.asked.push(options);
    return this.answer;
  }

  async askWithReason(options: unknown) {
    this.askedWithReason.push(options);
    return this.reason;
  }
}

function detail(partial: Partial<LabOrderDetail> = {}): LabOrderDetail {
  return {
    id: 5,
    orderCode: 'LAB-5',
    testName: 'Chest X-Ray',
    department: 'Imaging',
    status: 'Collected',
    stage: 'In Progress',
    narrativeFindings: '',
    isAbnormal: false,
    resultKind: 'narrative',
    allowsImages: true,
    images: [],
    parameters: [],
    patient: {
      id: 1,
      patientCode: 'P-1',
      name: 'Dela Cruz, Juan',
      firstName: 'Juan',
      lastName: 'Dela Cruz',
      gender: 'Male',
      dateOfBirth: '1990-01-01',
      age: 36,
    },
    ...partial,
  } as LabOrderDetail;
}

/**
 * A test that still owes `balance`, as the order detail reports it.
 * `visitBalance` is what the whole visit owes across every test on it, which
 * can be more than this one test's share - or nothing, when this is the only
 * test still unpaid.
 */
function owing(balance: number, visitBalance = balance) {
  return {
    payment: {
      charged: 450,
      paid: 450 - balance,
      balance,
      settled: balance <= 0,
      visit: {
        status: visitBalance > 0 ? 'Partial' : 'Paid',
        total: 500,
        paid: 500 - visitBalance,
        credit: 0,
        balance: visitBalance,
        settled: visitBalance <= 0,
      },
    },
  } as Partial<LabOrderDetail>;
}

function image(id: number, fileName: string): OrderImage {
  return {
    id,
    fileName,
    contentType: 'image/jpeg',
    sizeBytes: 2048,
    caption: '',
    uploadedBy: 'radtech',
    uploadedAt: '2026-12-05T09:00:00Z',
  };
}

function file(name: string, type: string, size = 128): File {
  const blob = new Blob([new Uint8Array(size)], { type });
  return new File([blob], name, { type });
}

function page(role = 'Staff') {
  const api = new ApiStub();
  const toast = new ToastStub();
  const confirm = new ConfirmStub();

  const component = new ResultEntry(
    api as unknown as ApiService,
    { role, is: (wanted: string) => wanted === role } as unknown as AuthService,
    { snapshot: { paramMap: { get: () => '5' } } } as unknown as ActivatedRoute,
    { navigate: () => {} } as unknown as Router,
    { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
    confirm as unknown as ConfirmService,
    toast as unknown as ToastService,
  );
  component.orderId = 5;

  return { component, api, toast, confirm };
}

describe('ResultEntry', () => {
  beforeAll(() => {
    // jsdom has no object URLs, and the page makes one per preview.
    URL.createObjectURL = () => 'blob:preview';
    URL.revokeObjectURL = () => {};
  });

  // ----------------------------------------------------------
  // Saving a reading
  // ----------------------------------------------------------

  it('says the laboratory order stays In Progress after a reading is saved', () => {
    const { component, api, toast } = page();
    api.order = detail({ department: 'Laboratory', testName: 'Semen Analysis' });
    api.saveResponse = { stage: 'In Progress' };
    component.loadOrder();
    component.narrativeFindings = 'Within normal limits';

    component.saveResults();

    expect(toast.successes).toEqual([
      'Reading saved. The order stays In Progress until it is released.',
    ]);
  });

  it('says nothing of the sort where the study is still to be read', () => {
    const { component, api, toast } = page();
    api.order = detail();
    api.saveResponse = { stage: 'For Reading' };
    component.loadOrder();
    component.narrativeFindings = 'No acute findings';

    component.saveResults();

    expect(toast.successes).toEqual(['Results saved.']);
  });

  it('offers Release only once a reading has been encoded', () => {
    const { component, api } = page();

    api.order = detail({ status: 'Collected' });
    component.loadOrder();
    expect(component.canRelease).toBe(false);

    api.order = detail({ status: 'Resulted', stage: 'In Progress' });
    component.loadOrder();
    expect(component.canRelease).toBe(true);
  });

  it('keeps what was typed when the save fails', () => {
    const { component, api, toast } = page();
    api.order = detail();
    component.loadOrder();
    component.narrativeFindings = 'No acute findings';

    api.post = () => throwError(() => ({ error: { message: 'Database unavailable.' } }));
    component.saveResults();

    expect(toast.errors).toEqual(['Database unavailable.']);
    expect(component.narrativeFindings).toBe('No acute findings');
    expect(component.isSaving).toBe(false);
  });

  // ----------------------------------------------------------
  // Images
  // ----------------------------------------------------------

  it('takes JPG, JPEG and PNG', () => {
    expect(ResultEntry.isAcceptedImage(file('scan.jpg', 'image/jpeg'))).toBe(true);
    expect(ResultEntry.isAcceptedImage(file('scan.jpeg', 'image/jpg'))).toBe(true);
    expect(ResultEntry.isAcceptedImage(file('scan.png', 'image/png'))).toBe(true);
    // Some machines send no useful type at all; the name decides then.
    expect(ResultEntry.isAcceptedImage(file('scan.JPG', 'application/octet-stream'))).toBe(true);
  });

  it('refuses anything else', () => {
    expect(ResultEntry.isAcceptedImage(file('report.pdf', 'application/pdf'))).toBe(false);
    expect(ResultEntry.isAcceptedImage(file('clip.gif', 'image/gif'))).toBe(false);
    expect(ResultEntry.isAcceptedImage(file('notes.txt', 'text/plain'))).toBe(false);
  });

  it('stages a chosen image and says why it refused the others', () => {
    const { component, api } = page();
    api.order = detail();
    component.loadOrder();

    component.onImagesChosen(chosen([
      file('scan.jpg', 'image/jpeg'),
      file('report.pdf', 'application/pdf'),
    ]));

    expect(component.stagedImages.map((i) => i.file.name)).toEqual(['scan.jpg']);
    expect(component.imageError).toContain('report.pdf');
  });

  it('refuses an image over the size limit', () => {
    const { component, api } = page();
    api.order = detail();
    component.loadOrder();

    const huge = file('huge.jpg', 'image/jpeg', component.maxImageMb * 1024 * 1024 + 1);
    component.onImagesChosen(chosen([huge]));

    expect(component.stagedImages).toEqual([]);
    expect(component.imageError).toContain('10 MB');
  });

  it('lets a staged image be taken back out before anything is sent', () => {
    const { component, api } = page();
    api.order = detail();
    component.loadOrder();

    component.onImagesChosen(chosen([file('scan.jpg', 'image/jpeg')]));
    component.removeStagedImage(0);

    expect(component.stagedImages).toEqual([]);
    expect(api.posts).toEqual([]);
  });

  it('sends the staged images once the reading is saved', () => {
    const { component, api } = page();
    api.order = detail();
    component.loadOrder();
    component.narrativeFindings = 'No acute findings';
    component.onImagesChosen(chosen([file('scan.jpg', 'image/jpeg')]));

    component.saveResults();

    expect(api.posts.map((p) => p.path)).toEqual([
      'lab/orders/5/results',
      'lab/orders/5/images',
    ]);
    expect(component.stagedImages).toEqual([]);
  });

  it('keeps the images already filed when the reading is read again', () => {
    const { component, api } = page();
    api.order = detail({ images: [image(1, 'first.jpg'), image(2, 'second.png')] });

    component.loadOrder();
    expect(component.images.map((i) => i.fileName)).toEqual(['first.jpg', 'second.png']);

    // A second read - what a save does when it finishes - brings them back.
    component.loadOrder();
    expect(component.images.map((i) => i.fileName)).toEqual(['first.jpg', 'second.png']);
  });

  it('only offers the images card where the study files them', () => {
    const { component, api } = page();

    api.order = detail({ allowsImages: false });
    component.loadOrder();
    expect(component.allowsImages).toBe(false);
    expect(component.canEditImages).toBe(false);

    api.order = detail({ allowsImages: true });
    component.loadOrder();
    expect(component.canEditImages).toBe(true);

    // A released result is a signed record; nothing more goes on it.
    api.order = detail({ allowsImages: true, status: 'Released' });
    component.loadOrder();
    expect(component.allowsImages).toBe(true);
    expect(component.canEditImages).toBe(false);
  });

  it('removes a filed image only after it is confirmed', async () => {
    const { component, api, confirm } = page();
    api.order = detail({ images: [image(1, 'first.jpg')] });
    component.loadOrder();

    confirm.answer = false;
    await component.removeImage(image(1, 'first.jpg'));
    expect(api.deletes).toEqual([]);
    expect(component.images.length).toBe(1);

    confirm.answer = true;
    await component.removeImage(image(1, 'first.jpg'));
    expect(api.deletes).toEqual(['lab/orders/5/images/1']);
    expect(component.images).toEqual([]);
  });

  it('reads a file size back in something human', () => {
    const { component } = page();

    expect(component.imageSize(512)).toBe('512 B');
    expect(component.imageSize(2048)).toBe('2 KB');
    expect(component.imageSize(1_572_864)).toBe('1.5 MB');
  });

  // ----------------------------------------------------------
  // Releasing against the money
  // ----------------------------------------------------------

  it('releases a test that is paid for even while the visit owes on others', async () => {
    const { component, api, confirm, toast } = page('Staff');
    // This test is settled; the visit still owes 200 on its other tests.
    api.order = detail({ status: 'Resulted', ...owing(0, 200) });
    component.loadOrder();

    expect(component.isSettled).toBe(true);
    expect(component.wouldWaive).toBe(false);
    expect(component.visitOwesMore).toBe(true);
    expect(component.visitBalance).toBe(200);

    await component.releaseResults();

    // A plain confirmation, not a waiver: nothing is being written off.
    expect(confirm.askedWithReason.length).toBe(0);
    expect(confirm.asked.length).toBe(1);
    const release = api.posts.find((p) => p.path.endsWith('/release'));
    expect(release?.body).toEqual({ overrideReason: '' });
    expect(toast.errors).toEqual([]);
  });

  it('holds back a test that is unpaid even while the visit is settled overall', async () => {
    const { component, api, toast } = page('Staff');
    // Credit on the visit has not reached this test.
    api.order = detail({ status: 'Resulted', ...owing(450, 0) });
    component.loadOrder();

    await component.releaseResults();

    expect(component.wouldWaive).toBe(true);
    expect(toast.errors).toEqual([
      'This test still owes PHP 450.00. Take the payment at the cashier first.',
    ]);
  });

  it('says nothing about the visit when the visit owes nothing', () => {
    const { component, api } = page();
    api.order = detail({ status: 'Resulted', ...owing(0, 0) });
    component.loadOrder();

    expect(component.visitOwesMore).toBe(false);
  });

  it('treats an order with no payment block as settled', () => {
    const { component, api } = page();
    api.order = detail({ status: 'Resulted' });
    component.loadOrder();

    // Nothing to go on is not the same as unpaid; the API is the authority
    // and it refuses on its own reading.
    expect(component.isSettled).toBe(true);
    expect(component.wouldWaive).toBe(false);
    expect(component.balance).toBe(0);
  });

  it('sends a plain release when the visit is paid up', async () => {
    const { component, api, confirm } = page();
    api.order = detail({ status: 'Resulted', ...owing(0) });
    component.loadOrder();

    await component.releaseResults();

    expect(confirm.askedWithReason.length).toBe(0);
    const release = api.posts.find((p) => p.path.endsWith('/release'));
    expect(release?.body).toEqual({ overrideReason: '' });
  });

  it('turns a clerk away from an unpaid release without asking anything', async () => {
    const { component, api, toast, confirm } = page('Staff');
    api.order = detail({ status: 'Resulted', ...owing(350) });
    component.loadOrder();

    await component.releaseResults();

    expect(component.wouldWaive).toBe(true);
    expect(component.canWaive).toBe(false);
    expect(confirm.asked.length).toBe(0);
    expect(confirm.askedWithReason.length).toBe(0);
    expect(api.posts.some((p) => p.path.endsWith('/release'))).toBe(false);
    expect(toast.errors).toEqual([
      'This test still owes PHP 350.00. Take the payment at the cashier first.',
    ]);
  });

  it('lets an administrator waive it, and carries the reason to the API', async () => {
    const { component, api, toast, confirm } = page('Admin');
    api.order = detail({ status: 'Resulted', ...owing(350) });
    component.loadOrder();
    confirm.reason = 'Charity case, approved by Dr Reyes';

    await component.releaseResults();

    expect(confirm.askedWithReason.length).toBe(1);
    const release = api.posts.find((p) => p.path.endsWith('/release'));
    expect(release?.body).toEqual({ overrideReason: 'Charity case, approved by Dr Reyes' });
    expect(toast.successes).toEqual([
      'Result released, with the balance waived and recorded.',
    ]);
  });

  it('sends nothing when the administrator backs out of the waiver', async () => {
    const { component, api, confirm } = page('Admin');
    api.order = detail({ status: 'Resulted', ...owing(350) });
    component.loadOrder();
    confirm.reason = null;

    await component.releaseResults();

    expect(api.posts.some((p) => p.path.endsWith('/release'))).toBe(false);
  });

  it('shows the API its own words when it refuses the release', async () => {
    const { component, api, toast } = page('Admin');
    api.order = detail({ status: 'Resulted', ...owing(350) });
    component.loadOrder();
    api.releaseError = { error: { message: 'V-2026-0004 still owes 350.00.' } };

    await component.releaseResults();

    expect(toast.errors).toEqual(['V-2026-0004 still owes 350.00.']);
  });

  it('refuses to print a result sheet before the result is released', () => {
    const { component, api, toast } = page();
    api.order = detail({ status: 'Resulted', ...owing(0) });
    component.loadOrder();

    component.print();

    expect(component.isPrinting).toBe(false);
    expect(toast.errors).toEqual([
      'Release the result first \u2014 the sheet is the released copy.',
    ]);
  });

  it('builds the monogram from the name parts, not from the label', () => {
    const { component } = page();
    const patient = detail().patient;

    // "Dela Cruz, Juan" split on spaces would read as D and C.
    expect(component.initials(patient)).toBe('DJ');
  });
});

/** A file picker's change event carrying the given files. */
function chosen(files: File[]): Event {
  return {
    target: { files, value: 'C:\\fakepath\\scan.jpg' },
  } as unknown as Event;
}
