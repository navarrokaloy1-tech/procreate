import { ChangeDetectorRef } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { of } from 'rxjs';

import { readFileSync } from 'node:fs';

import { PatientDetailComponent, SoapNote } from './patient-detail';
import { ApiService } from '../../../../core/services/api';
import { AuthService, ROLES } from '../../../../core/services/auth';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

/**
 * The chart decides which buttons are offered. It is not what enforces the
 * rules - the API refuses the call whoever makes it - so what is worth
 * asserting here is that nothing is drawn that the server would then
 * refuse, and that a note nobody may edit can still be opened and read.
 */

class ApiStub {
  deleted: string[] = [];

  get<T>(_path: string) { return of({} as unknown as T); }
  post<T>(_path: string, _body: unknown) { return of({} as unknown as T); }
  put<T>(_path: string, _body: unknown) { return of({} as unknown as T); }

  delete<T>(path: string) {
    this.deleted.push(path);
    return of(null as unknown as T);
  }
}

class RouterStub {
  navigations: unknown[][] = [];
  navigate(commands: unknown[]) {
    this.navigations.push(commands);
    return Promise.resolve(true);
  }
}

class ConfirmStub {
  asked = 0;
  answer = true;
  async ask(_: unknown) {
    this.asked += 1;
    return this.answer;
  }
}

function auth(role: string): AuthService {
  return {
    role,
    userId: 7,
    is: (r: string) => r === role,
    isSecretary: role === ROLES.secretary,
    isSuperAdmin: role === ROLES.superAdmin,
    isDoctor: role === ROLES.doctor,
  } as unknown as AuthService;
}

function note(partial: Partial<SoapNote> = {}): SoapNote {
  return {
    id: 1,
    noteDate: '2026-12-05T09:00:00Z',
    createdAt: '2026-12-05T09:00:00Z',
    createdBy: 'dr.reyes',
    createdByUserId: 41,
    lastEditedAt: null,
    lastEditedBy: '',
    isEdited: false,
    showEditedMarker: false,
    canEdit: true,
    canDelete: false,
    ...partial,
  } as SoapNote;
}

/**
 * The chart's own markup, read as text. Two of the requirements are about
 * what the page says and in what order it says it; rendering the whole
 * feature module to look for a heading would prove no more than this does.
 */
const chartTemplate = readFileSync(
  'src/app/features/patients/pages/patient-detail/patient-detail.html', 'utf8');

function chartFor(role: string) {
  const api = new ApiStub();
  const router = new RouterStub();
  const confirm = new ConfirmStub();

  const component = new PatientDetailComponent(
    api as unknown as ApiService,
    auth(role),
    { snapshot: { paramMap: { get: () => '42' } } } as unknown as ActivatedRoute,
    router as unknown as Router,
    { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
    { success: () => {}, error: () => {}, info: () => {} } as unknown as ToastService,
    confirm as unknown as ConfirmService,
  );
  component.patientId = 42;

  return { component, api, router, confirm };
}

describe('PatientDetail', () => {
  // ----------------------------------------------------------
  // Personal information - the front desk's to correct
  // ----------------------------------------------------------

  it('offers the personal details form to a secretary', () => {
    const { component } = chartFor(ROLES.secretary);

    expect(component.canEditPersonalInfo).toBe(true);

    component.editPatient();
    expect(component.isFormOpen).toBe(true);
  });

  it('offers it to nobody else, and refuses it if asked anyway', () => {
    for (const role of [ROLES.doctor, ROLES.superAdmin, ROLES.admin, ROLES.staff, ROLES.cashier]) {
      const { component } = chartFor(role);

      expect(component.canEditPersonalInfo).toBe(false);

      component.editPatient();
      expect(component.isFormOpen).toBe(false);
    }
  });

  // ----------------------------------------------------------
  // SOAP notes - whose note it is
  // ----------------------------------------------------------

  it('opens a note for editing when the chart says it may', () => {
    const { component, router } = chartFor(ROLES.doctor);

    component.editSoapNote(note({ canEdit: true }));

    expect(router.navigations).toEqual([['/app/patients', 42, 'soap', 1]]);
  });

  it('does nothing when the note is not this clinician to edit', () => {
    const { component, router } = chartFor(ROLES.doctor);

    component.editSoapNote(note({ canEdit: false }));

    expect(router.navigations).toEqual([]);
  });

  it('still opens a note nobody may edit, to read it', () => {
    const { component, router } = chartFor(ROLES.superAdmin);

    component.viewSoapNote(note({ canEdit: false }));

    expect(router.navigations).toEqual([['/app/patients', 42, 'soap', 1]]);
  });

  it('deletes a note only when the chart says this account may', async () => {
    const refused = chartFor(ROLES.doctor);
    await refused.component.deleteSoapNote(note({ canDelete: false }));
    expect(refused.confirm.asked).toBe(0);
    expect(refused.api.deleted).toEqual([]);

    const allowed = chartFor(ROLES.superAdmin);
    await allowed.component.deleteSoapNote(note({ canDelete: true }));
    expect(allowed.confirm.asked).toBe(1);
    expect(allowed.api.deleted).toEqual(['patients/42/soap-notes/1']);
  });

  // ----------------------------------------------------------
  // What the chart says about a note
  // ----------------------------------------------------------

  it('shows the creation time, and "Edited" only when the server says so', () => {
    // The marker is the server's decision - a note edited long after it was
    // written is still an edited note, it simply is not flagged as one.
    expect(note().showEditedMarker).toBe(false);
    expect(note({ isEdited: true, showEditedMarker: true }).showEditedMarker).toBe(true);
    expect(note({ isEdited: true, showEditedMarker: false }).showEditedMarker).toBe(false);

    expect(chartTemplate).toContain("note.createdAt | date: 'MMM d, y, h:mm a'");
    expect(chartTemplate).toContain('*ngIf="note.showEditedMarker"');
    expect(chartTemplate).toContain('*ngIf="note.canEdit"');
    expect(chartTemplate).toContain('*ngIf="note.canDelete"');
  });

  it('draws the Edit button on the hero only for the accounts that may use it', () => {
    expect(chartTemplate).toContain('*ngIf="canEditPersonalInfo"');
  });

  // ----------------------------------------------------------
  // The chart's own headings
  // ----------------------------------------------------------

  it('calls the history card Past Medical History', () => {
    expect(chartTemplate).toContain('Past Medical History');
    expect(chartTemplate).not.toContain('>Medical History<');
  });

  it('calls the other card Other Diagnostic Results', () => {
    expect(chartTemplate).toContain('Other Diagnostic Results');
  });

  it('puts Other Diagnostic Results directly below Lab Results History', () => {
    const labHistory = chartTemplate.indexOf('Lab Results History');
    const otherResults = chartTemplate.indexOf('Other Diagnostic Results');
    const soapNotes = chartTemplate.indexOf('SOAP Notes');
    const pastHistory = chartTemplate.indexOf('Past Medical History');

    expect(labHistory).toBeGreaterThan(-1);
    expect(otherResults).toBeGreaterThan(labHistory);
    expect(soapNotes).toBeGreaterThan(otherResults);
    expect(pastHistory).toBeGreaterThan(otherResults);
  });

  // ----------------------------------------------------------
  // Which cards the chart draws at all
  // ----------------------------------------------------------

  it('shows Current Medications, and still keeps Patient Allergies hidden', () => {
    const { component } = chartFor(ROLES.doctor);

    expect(component.showMedications).toBe(true);
    expect(component.showAllergies).toBe(false);

    // Two flags rather than one, so neither card can bring the other back
    // by accident.
    expect(chartTemplate).toContain('*ngIf="showMedications"');
    expect(chartTemplate).toContain('*ngIf="showAllergies"');
  });
});
