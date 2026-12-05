import { ChangeDetectorRef } from '@angular/core';
import { Router } from '@angular/router';
import { of } from 'rxjs';

import { LabOrder, LabOrders } from './lab-orders';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';
import { ToastService } from '../../../../core/services/toast';

/**
 * The console is driven through its own methods rather than its template:
 * what is worth asserting here is the order patients come out in, and which
 * stage tabs each department offers, neither of which the markup decides.
 *
 * Built by hand rather than through TestBed for that reason - rendering the
 * page would pull in the whole feature module and tell us nothing more.
 *
 * Sorting is the part that bites. "Dela Cruz, Juan" read as a string sorts
 * under D, which is right, but splitting it on spaces would give the wrong
 * surname and the wrong initials - so every assertion below uses names that
 * would come out differently if the label were taken apart again.
 */

class ApiStub {
  /** Paths asked for, in order, so a test can assert what was requested. */
  calls: string[] = [];

  orders: LabOrder[] = [];
  stages: { stages: string[]; defaultStage: string } | null = null;

  get<T>(path: string, _params?: Record<string, unknown>) {
    this.calls.push(path);

    if (path === 'lab/orders') return of(this.orders as unknown as T);
    if (path === 'lab/stages') {
      return of((this.stages ?? {
        stages: ['Pending', 'In Progress', 'For Reading', 'Completed', 'Cancelled', 'All Orders'],
        defaultStage: 'In Progress',
      }) as unknown as T);
    }
    if (path === 'lab/departments') return of([] as unknown as T);

    return of(null as unknown as T);
  }

  post<T>(_path: string, _body: unknown) { return of(null as unknown as T); }
  delete<T>(_path: string) { return of(null as unknown as T); }
}

class ToastStub {
  success(_: string) {}
  error(_: string) {}
  info(_: string) {}
}

class ConfirmStub {
  async ask(_: unknown) { return true; }
}

function order(id: number, firstName: string, lastName: string): LabOrder {
  return {
    id,
    orderCode: `LAB-${id}`,
    visitCode: `V-${id}`,
    patientId: id,
    patientName: `${lastName}, ${firstName}`,
    patientFirstName: firstName,
    patientLastName: lastName,
    patientCode: `P-${id}`,
    testName: 'Hemoglobin',
    testCode: 'HGB',
    department: 'Laboratory',
    categoryName: 'Hematology',
    specimenBarcode: `B${id}`,
    status: 'Collected',
    stage: 'In Progress',
    isAbnormal: false,
    resultKind: 'parameters',
    allowsImages: false,
    orderedDate: '2026-12-01T00:00:00Z',
    collectedDate: null,
    releasedDate: null,
  } as LabOrder;
}

describe('LabOrders', () => {
  let component: LabOrders;
  let api: ApiStub;

  beforeEach(() => {
    api = new ApiStub();

    component = new LabOrders(
      api as unknown as ApiService,
      { navigate: () => {} } as unknown as Router,
      { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
      new ConfirmStub() as unknown as ConfirmService,
      new ToastStub() as unknown as ToastService,
    );
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  // ----------------------------------------------------------
  // Which tab the console opens on
  // ----------------------------------------------------------

  it('opens on In Progress rather than on everything ever ordered', () => {
    expect(component.activeStage).toBe('In Progress');
  });

  it('keeps All Orders at the end of the strip', () => {
    expect(component.stageFilters[component.stageFilters.length - 1]).toBe('All Orders');
    expect(component.stageFilters[component.stageFilters.length - 2]).toBe('Cancelled');
  });

  it('takes the laboratory strip from the API, without a reading tab', () => {
    api.stages = {
      stages: ['Pending', 'In Progress', 'Completed', 'Cancelled', 'All Orders'],
      defaultStage: 'In Progress',
    };

    component.loadStages();

    expect(component.stageFilters).not.toContain('For Reading');
    expect(component.stageFilters[component.stageFilters.length - 1]).toBe('All Orders');
  });

  it('drops a selected tab the department no longer offers', () => {
    component.activeStage = 'For Reading';
    api.stages = {
      stages: ['Pending', 'In Progress', 'Completed', 'Cancelled', 'All Orders'],
      defaultStage: 'In Progress',
    };

    component.loadStages();

    expect(component.activeStage).toBe('In Progress');
  });

  it('goes back to In Progress when the department changes', () => {
    component.activeStage = 'Completed';

    component.onDepartmentChange('Imaging');

    expect(component.activeDepartment).toBe('Imaging');
    expect(component.activeStage).toBe('In Progress');
    expect(api.calls).toContain('lab/stages');
  });

  it('counts the default tab as no filter at all', () => {
    expect(component.hasFilters).toBe(false);

    component.activeStage = 'Completed';
    expect(component.hasFilters).toBe(true);

    component.clearFilters();
    expect(component.activeStage).toBe('In Progress');
  });

  // ----------------------------------------------------------
  // Patient names and the order they come out in
  // ----------------------------------------------------------

  it('lists orders A-Z by surname, then by first name', () => {
    component.orders = [
      order(1, 'Zoe', 'Santos'),
      order(2, 'Juan', 'Dela Cruz'),
      order(3, 'Ana', 'Santos'),
      order(4, 'Bea', 'Abad'),
    ];

    expect(component.visibleOrders.map((o) => o.patientName)).toEqual([
      'Abad, Bea',
      'Dela Cruz, Juan',
      'Santos, Ana',
      'Santos, Zoe',
    ]);
  });

  it('keeps a compound surname whole when sorting', () => {
    // Split on spaces, "Dela Cruz" would sort on "Cruz" and land first.
    component.orders = [
      order(1, 'Bea', 'Espino'),
      order(2, 'Juan', 'Dela Cruz'),
      order(3, 'Ana', 'Cruz'),
    ];

    expect(component.visibleOrders.map((o) => o.patientName)).toEqual([
      'Cruz, Ana',
      'Dela Cruz, Juan',
      'Espino, Bea',
    ]);
  });

  it('is still in order after a filter has been applied', () => {
    component.orders = [
      order(1, 'Zoe', 'Santos'),
      order(2, 'Bea', 'Abad'),
    ];
    component.orders[0].specimenBarcode = 'MATCH';
    component.orders[1].specimenBarcode = 'MATCH';
    component.scanFilter = 'match';

    expect(component.visibleOrders.map((o) => o.patientName)).toEqual([
      'Abad, Bea',
      'Santos, Zoe',
    ]);
  });

  it('groups patients in the same order', () => {
    component.orders = [
      order(1, 'Zoe', 'Santos'),
      order(2, 'Juan', 'Dela Cruz'),
    ];

    expect(component.patientGroups.map((g) => g.patientName)).toEqual([
      'Dela Cruz, Juan',
      'Santos, Zoe',
    ]);
  });

  it('builds the monogram from the name parts, not from the label', () => {
    // "Dela Cruz, Juan" split on spaces would read as D and C.
    expect(component.initials(order(1, 'Juan', 'Dela Cruz'))).toBe('DJ');
    expect(component.initials({ patientFirstName: 'Ana', patientLastName: 'Reyes' })).toBe('RA');
    expect(component.initials({})).toBe('');
  });
});
