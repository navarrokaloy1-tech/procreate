import { ChangeDetectorRef } from '@angular/core';
import { readFileSync } from 'node:fs';
import { ActivatedRoute, Router } from '@angular/router';
import { of } from 'rxjs';

import { SoapNotePageComponent } from './soap-note';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

/**
 * The note editor opens as a reader when the note is not this clinician's
 * to change. It still shows the note - another doctor and the clinic
 * administrator both have every reason to read one - it simply has nothing
 * to save.
 */

const template = readFileSync(
  'src/app/features/patients/pages/soap-note/soap-note.html', 'utf8');

class ApiStub {
  posts: string[] = [];
  puts: string[] = [];

  note: Record<string, unknown> = {};

  get<T>(path: string) {
    if (path.includes('soap-notes')) {
      return of({ data: [{ id: 5, ...this.note }] } as unknown as T);
    }
    return of({ id: 42, firstName: 'Juan', lastName: 'Dela Cruz' } as unknown as T);
  }

  post<T>(path: string, _body: unknown) {
    this.posts.push(path);
    return of({ id: 5 } as unknown as T);
  }

  put<T>(path: string, _body: unknown) {
    this.puts.push(path);
    return of({ id: 5 } as unknown as T);
  }

  delete<T>(_path: string) { return of(null as unknown as T); }
  getBlob(_path: string) { return of(new Blob([new Uint8Array([1])])); }
}

function editor(noteId: string | null) {
  const api = new ApiStub();
  const component = new SoapNotePageComponent(
    api as unknown as ApiService,
    {
      snapshot: {
        paramMap: { get: (key: string) => (key === 'noteId' ? noteId : '42') },
      },
    } as unknown as ActivatedRoute,
    { navigate: () => {} } as unknown as Router,
    { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
    { success: () => {}, error: () => {}, info: () => {} } as unknown as ToastService,
    { ask: async () => true } as unknown as ConfirmService,
  );
  return { component, api };
}

describe('SoapNotePageComponent', () => {
  it('opens a new note ready to be written', () => {
    const { component } = editor(null);
    component.ngOnInit();

    expect(component.isReadOnly).toBe(false);
    expect(component.title).toBe('New SOAP Note');
  });

  it('opens the author\'s own note for editing', () => {
    const { component, api } = editor('5');
    api.note = { canEdit: true, chiefComplaint: 'Headache', createdAt: '2026-12-05T09:00:00Z' };

    component.ngOnInit();

    expect(component.isReadOnly).toBe(false);
    expect(component.title).toBe('Edit SOAP Note');
  });

  it('opens somebody else\'s note to be read, not changed', () => {
    const { component, api } = editor('5');
    api.note = { canEdit: false, chiefComplaint: 'Headache', createdAt: '2026-12-05T09:00:00Z' };

    component.ngOnInit();

    expect(component.isReadOnly).toBe(true);
    expect(component.title).toBe('SOAP Note');
    // The note is still there to read.
    expect(component.draft.chiefComplaint).toBe('Headache');
  });

  it('saves nothing from a note it may not change', () => {
    const { component, api } = editor('5');
    api.note = { canEdit: false, chiefComplaint: 'Headache' };
    component.ngOnInit();

    component.save();

    expect(api.puts).toEqual([]);
    expect(api.posts).toEqual([]);
  });

  it('carries the creation time and the Edited marker through from the API', () => {
    const { component, api } = editor('5');
    api.note = {
      canEdit: true,
      createdAt: '2026-12-05T09:00:00Z',
      lastEditedAt: '2026-12-05T11:00:00Z',
      lastEditedBy: 'dr.reyes',
      showEditedMarker: true,
    };

    component.ngOnInit();

    expect(component.createdAt).toBe('2026-12-05T09:00:00Z');
    expect(component.showEditedMarker).toBe(true);
    expect(component.lastEditedBy).toBe('dr.reyes');
  });

  it('leaves the marker off a note nobody has edited', () => {
    const { component, api } = editor('5');
    api.note = { canEdit: true, createdAt: '2026-12-05T09:00:00Z' };

    component.ngOnInit();

    expect(component.showEditedMarker).toBe(false);
    expect(component.lastEditedAt).toBeNull();
  });

  it('disables the form and hides Save when the note is read-only', () => {
    expect(template).toContain('[disabled]="isReadOnly"');
    expect(template).toContain('*ngIf="!isReadOnly"');
    expect(template).toContain('showEditedMarker');
  });
});
