import { ChangeDetectorRef } from '@angular/core';
import { readFileSync } from 'node:fs';
import { Router } from '@angular/router';
import { of } from 'rxjs';

import { PatientListComponent } from './patient-list';
import { ApiService } from '../../../../core/services/api';
import { AuthService, ROLES } from '../../../../core/services/auth';
import { ConfirmService } from '../../../../core/services/confirm';

/**
 * The patient list offers the same Edit button the chart does, so it is
 * bound by the same rule: the front desk owns the demographic record.
 */

const template = readFileSync(
  'src/app/features/patients/pages/patient-list/patient-list.html', 'utf8');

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

function list(role: string) {
  const component = new PatientListComponent(
    { get: () => of({ data: [], total: 0 }) } as unknown as ApiService,
    auth(role),
    { navigate: () => {} } as unknown as Router,
    { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
    { ask: async () => true } as unknown as ConfirmService,
  );

  return { component };
}

describe('PatientListComponent', () => {
  it('should create', () => {
    expect(list(ROLES.secretary).component).toBeTruthy();
  });

  it('lets a secretary open a patient for editing', () => {
    const { component } = list(ROLES.secretary);

    expect(component.canEditPersonalInfo).toBe(true);

    component.editPatient(42);
    expect(component.isFormOpen).toBe(true);
    expect(component.formPatientId).toBe(42);
  });

  it('refuses everybody else, button or no button', () => {
    for (const role of [ROLES.doctor, ROLES.superAdmin, ROLES.admin, ROLES.staff, ROLES.cashier]) {
      const { component } = list(role);

      expect(component.canEditPersonalInfo).toBe(false);

      component.editPatient(42);
      expect(component.isFormOpen).toBe(false);
    }
  });

  it('draws the row Edit button only for the accounts that may use it', () => {
    expect(template).toContain('*ngIf="canEditPersonalInfo"');
  });
});
