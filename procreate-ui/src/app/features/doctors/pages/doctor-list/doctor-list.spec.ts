import { ChangeDetectorRef } from '@angular/core';
import { of, throwError } from 'rxjs';

import { DoctorListComponent } from './doctor-list';
import { ApiService } from '../../../../core/services/api';
import { ConfirmService } from '../../../../core/services/confirm';

/**
 * Blocking a doctor out, from the desk's side.
 *
 * The API decides all of this again, so what these cover is the part only
 * the form can get wrong: refusing to send a window that makes no sense,
 * keeping what was typed when the save comes back refused, and never
 * confirming anything about an appointment that was not asked for.
 */

class ApiStub {
  posts: { path: string; body: any }[] = [];
  puts: { path: string; body: any }[] = [];
  deletes: string[] = [];

  /** Set to make the next write come back refused. */
  refusal: unknown = null;

  get<T>(_path: string) { return of({ data: [] } as unknown as T); }

  post<T>(path: string, body: any) {
    this.posts.push({ path, body });
    if (this.refusal) return throwError(() => this.refusal);
    return of({ dayOff: row(1, body), conflicts: [] } as unknown as T);
  }

  put<T>(path: string, body: any) {
    this.puts.push({ path, body });
    if (this.refusal) return throwError(() => this.refusal);
    return of({ dayOff: row(1, body), conflicts: [] } as unknown as T);
  }

  delete<T>(path: string) {
    this.deletes.push(path);
    return of(null as unknown as T);
  }
}

function row(id: number, body: any) {
  return {
    id,
    date: body.date,
    reason: body.reason ?? '',
    isAllDay: body.isAllDay,
    startTime: body.startTime ?? '',
    endTime: body.endTime ?? '',
    window: body.isAllDay ? 'all day' : `${body.startTime} - ${body.endTime}`,
  };
}

function sheet() {
  const api = new ApiStub();
  const component = new DoctorListComponent(
    api as unknown as ApiService,
    { markForCheck: () => {}, detectChanges: () => {} } as unknown as ChangeDetectorRef,
    { ask: async () => true } as unknown as ConfirmService,
  );
  (component as any).editingId = 3;
  return { component, api };
}

describe('DoctorListComponent days off', () => {
  // ----------------------------------------------------------
  // What the form will let through
  // ----------------------------------------------------------

  it('starts on a whole day, with no times to fill in', () => {
    const { component } = sheet();

    expect(component.dayOffForm.isAllDay).toBe(true);
    expect(component.dayOffForm.startTime).toBe('');
    expect(component.dayOffWindowHint).toBe('');
  });

  it('needs a date before anything can be saved', () => {
    const { component } = sheet();

    expect(component.canSaveDayOff).toBe(false);

    component.dayOffForm.date = '2026-12-12';
    expect(component.canSaveDayOff).toBe(true);
  });

  it('offers a sensible window as soon as All day is unticked', () => {
    const { component } = sheet();
    component.dayOffForm.date = '2026-12-12';

    component.dayOffForm.isAllDay = false;
    component.onAllDayChange();

    expect(component.dayOffForm.startTime).toBe('09:00');
    expect(component.dayOffForm.endTime).toBe('12:00');
  });

  it('puts the window away again when All day goes back on', () => {
    const { component } = sheet();
    component.dayOffForm.isAllDay = false;
    component.onAllDayChange();

    component.dayOffForm.isAllDay = true;
    component.onAllDayChange();

    expect(component.dayOffForm.startTime).toBe('');
    expect(component.dayOffForm.endTime).toBe('');
  });

  it('will not save a part day without both times', () => {
    const { component } = sheet();
    component.dayOffForm = {
      date: '2026-12-12', reason: '', isAllDay: false, startTime: '09:00', endTime: '',
    };

    expect(component.canSaveDayOff).toBe(false);
    expect(component.dayOffWindowHint).toContain('start and end time');
  });

  it('will not save a window that ends before it starts', () => {
    const { component, api } = sheet();
    component.dayOffForm = {
      date: '2026-12-12', reason: '', isAllDay: false, startTime: '14:00', endTime: '09:00',
    };

    expect(component.canSaveDayOff).toBe(false);
    expect(component.dayOffWindowHint).toContain('later than the start time');

    component.saveDayOff();
    expect(api.posts).toEqual([]);
  });

  it('will not save a window of no length at all', () => {
    const { component } = sheet();
    component.dayOffForm = {
      date: '2026-12-12', reason: '', isAllDay: false, startTime: '09:00', endTime: '09:00',
    };

    expect(component.canSaveDayOff).toBe(false);
  });

  // ----------------------------------------------------------
  // Saving
  // ----------------------------------------------------------

  it('sends a whole-day block with no times on it', () => {
    const { component, api } = sheet();
    component.dayOffForm = {
      date: '2026-12-12', reason: 'Leave', isAllDay: true, startTime: '09:00', endTime: '12:00',
    };

    component.saveDayOff();

    expect(api.posts[0].path).toBe('doctors/3/days-off?force=false');
    expect(api.posts[0].body).toEqual({
      date: '2026-12-12', reason: 'Leave', isAllDay: true, startTime: '', endTime: '',
    });
  });

  it('sends a window as it was typed', () => {
    const { component, api } = sheet();
    component.dayOffForm = {
      date: '2026-12-12', reason: 'Round', isAllDay: false, startTime: '09:00', endTime: '11:00',
    };

    component.saveDayOff();

    expect(api.posts[0].body).toEqual({
      date: '2026-12-12', reason: 'Round', isAllDay: false, startTime: '09:00', endTime: '11:00',
    });
    expect(component.daysOff.map((d) => d.window)).toEqual(['09:00 - 11:00']);
  });

  it('puts an edit through as a change to that one block', () => {
    const { component, api } = sheet();
    component.editDayOff({
      id: 8, date: '2026-12-12T00:00:00Z', reason: 'Round',
      isAllDay: false, startTime: '09:00', endTime: '11:00', window: '9:00 AM - 11:00 AM',
    });

    expect(component.dayOffForm.date).toBe('2026-12-12');
    expect(component.editingDayOffId).toBe(8);

    component.dayOffForm.endTime = '12:00';
    component.saveDayOff();

    expect(api.puts[0].path).toBe('doctors/3/days-off/8?force=false');
    expect(api.posts).toEqual([]);
  });

  it('removes a block through its own endpoint', () => {
    const { component, api } = sheet();

    component.removeDayOff(8);

    expect(api.deletes).toEqual(['doctors/3/days-off/8']);
  });

  // ----------------------------------------------------------
  // Appointments already in the way
  // ----------------------------------------------------------

  it('shows the appointments in the way and keeps what was typed', () => {
    const { component, api } = sheet();
    api.refusal = {
      error: {
        message: 'One appointment is already booked in that period.',
        requiresConfirmation: true,
        conflicts: [{
          id: 11, appointmentCode: 'A-11', scheduledAt: '2026-12-12T10:00:00Z',
          patientName: 'Dela Cruz, Juan', status: 'Scheduled',
        }],
      },
    };
    component.dayOffForm = {
      date: '2026-12-12', reason: 'Round', isAllDay: false, startTime: '09:00', endTime: '11:00',
    };

    component.saveDayOff();

    expect(component.dayOffConflicts.map((c) => c.patientName)).toEqual(['Dela Cruz, Juan']);
    expect(component.dayOffError).toContain('already booked');

    // Nothing saved, and the form still holds the window.
    expect(component.daysOff).toEqual([]);
    expect(component.dayOffForm.startTime).toBe('09:00');
    expect(component.dayOffForm.endTime).toBe('11:00');
  });

  it('blocks the time anyway only when the desk says so', () => {
    const { component, api } = sheet();
    api.refusal = {
      error: { message: 'Already booked.', requiresConfirmation: true, conflicts: [] },
    };
    component.dayOffForm = {
      date: '2026-12-12', reason: '', isAllDay: false, startTime: '09:00', endTime: '11:00',
    };
    component.saveDayOff();

    api.refusal = null;
    component.confirmDayOffOverAppointments();

    expect(api.posts.map((p) => p.path)).toEqual([
      'doctors/3/days-off?force=false',
      'doctors/3/days-off?force=true',
    ]);
  });

  it('says plainly when a block simply could not be saved', () => {
    const { component, api } = sheet();
    api.refusal = { error: {} };
    component.dayOffForm = {
      date: '2026-12-12', reason: '', isAllDay: true, startTime: '', endTime: '',
    };

    component.saveDayOff();

    expect(component.dayOffError).toBe('That blocked period could not be saved.');
  });

  // ----------------------------------------------------------
  // How the list reads
  // ----------------------------------------------------------

  it('lists whole days first, then the windows in clock order', () => {
    const byWhen = (DoctorListComponent as any).byWhen;
    const rows = [
      { id: 1, date: '2026-12-13', isAllDay: false, startTime: '14:00', endTime: '16:00' },
      { id: 2, date: '2026-12-13', isAllDay: false, startTime: '09:00', endTime: '11:00' },
      { id: 3, date: '2026-12-13', isAllDay: true, startTime: '', endTime: '' },
      { id: 4, date: '2026-12-12', isAllDay: false, startTime: '15:00', endTime: '16:00' },
    ];

    expect([...rows].sort(byWhen).map((r) => r.id)).toEqual([4, 3, 2, 1]);
  });
});
