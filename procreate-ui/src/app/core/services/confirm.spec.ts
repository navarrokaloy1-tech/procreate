import { ConfirmService } from './confirm';

/**
 * The confirm dialog, with the reason field that was added for releasing a
 * result that has not been paid for.
 *
 * The point of the field is that the yes cannot be given without it, so these
 * tests are mostly about what the service refuses to settle.
 */
describe('ConfirmService', () => {
  it('answers a plain ask with true or false', async () => {
    const confirm = new ConfirmService();

    const yes = confirm.ask({ message: 'Release this result?' });
    confirm.accept();
    expect(await yes).toBe(true);

    const no = confirm.ask({ message: 'Release this result?' });
    confirm.dismiss();
    expect(await no).toBe(false);
  });

  it('will not accept while a required reason is blank', async () => {
    const confirm = new ConfirmService();
    let settled = false;

    const answer = confirm
      .askWithReason({ message: 'Release unpaid?', promptLabel: 'Why?' })
      .then((value) => {
        settled = true;
        return value;
      });

    confirm.accept();
    await Promise.resolve();
    expect(settled).toBe(false);
    expect(confirm.request()).not.toBeNull();

    // Whitespace is not a reason either.
    confirm.reason.set('   ');
    confirm.accept();
    await Promise.resolve();
    expect(settled).toBe(false);

    confirm.reason.set('  HMO settles monthly  ');
    confirm.accept();
    expect(await answer).toBe('HMO settles monthly');
  });

  it('answers null when the reason dialog is dismissed', async () => {
    const confirm = new ConfirmService();

    const answer = confirm.askWithReason({ message: 'Release unpaid?', promptLabel: 'Why?' });
    confirm.reason.set('typed, then thought better of it');
    confirm.dismiss();

    expect(await answer).toBeNull();
    expect(confirm.reason()).toBe('');
  });

  it('answers an empty string, not the typed text, where no reason was asked for', async () => {
    const confirm = new ConfirmService();

    const answer = confirm.ask({ message: 'Release this result?' });
    confirm.reason.set('left over from somewhere');
    confirm.accept();

    expect(await answer).toBe(true);
  });

  it('closes an open dialog rather than stranding its caller', async () => {
    const confirm = new ConfirmService();

    const first = confirm.askWithReason({ message: 'First', promptLabel: 'Why?' });
    const second = confirm.ask({ message: 'Second' });

    expect(await first).toBeNull();
    expect(confirm.request()?.message).toBe('Second');
    expect(confirm.reason()).toBe('');

    confirm.accept();
    expect(await second).toBe(true);
  });

  it('carries the prompt labels through to the dialog', () => {
    const confirm = new ConfirmService();

    confirm.askWithReason({
      message: 'Release unpaid?',
      promptLabel: 'Why is this being released unpaid?',
      promptPlaceholder: 'e.g. HMO settles monthly',
      confirmLabel: 'Release unpaid',
      tone: 'danger',
    });

    const request = confirm.request();
    expect(request?.promptLabel).toBe('Why is this being released unpaid?');
    expect(request?.promptPlaceholder).toBe('e.g. HMO settles monthly');
    expect(request?.confirmLabel).toBe('Release unpaid');
  });

  it('leaves the prompt empty for an ask that does not want one', () => {
    const confirm = new ConfirmService();

    confirm.ask({ message: 'Release this result?' });

    expect(confirm.request()?.promptLabel).toBe('');
  });
});
