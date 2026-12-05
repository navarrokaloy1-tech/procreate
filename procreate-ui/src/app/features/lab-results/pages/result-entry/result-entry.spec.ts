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

  get<T>(_path: string) { return of(this.order as unknown as T); }

  getBlob(_path: string) { return of(new Blob([new Uint8Array([1, 2])])); }

  post<T>(path: string, body: unknown) {
    this.posts.push({ path, body });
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
  async ask(_: unknown) { return this.answer; }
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

function page() {
  const api = new ApiStub();
  const toast = new ToastStub();
  const confirm = new ConfirmStub();

  const component = new ResultEntry(
    api as unknown as ApiService,
    { role: 'Staff' } as unknown as AuthService,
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
