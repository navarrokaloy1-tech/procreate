import { Injectable, signal } from '@angular/core';

export interface ConfirmOptions {
  title?: string;
  message: string;
  detail?: string;
  confirmLabel?: string;
  cancelLabel?: string;
  /** 'danger' paints the confirm button red; use it for destructive actions. */
  tone?: 'danger' | 'primary';
  /**
   * Set to ask for a line of text along with the yes. The label goes above
   * the field, and the dialog will not accept until something is typed, so a
   * reason that has to be recorded cannot be skipped past.
   */
  promptLabel?: string;
  promptPlaceholder?: string;
}

interface ConfirmRequest extends Required<Omit<ConfirmOptions, 'detail' | 'promptLabel' | 'promptPlaceholder'>> {
  detail: string;
  promptLabel: string;
  promptPlaceholder: string;
}

@Injectable({ providedIn: 'root' })
export class ConfirmService {
  readonly request = signal<ConfirmRequest | null>(null);

  /** What has been typed into the prompt field, when one is being shown. */
  readonly reason = signal('');

  private resolver: ((answer: string | null) => void) | null = null;

  ask(options: ConfirmOptions): Promise<boolean> {
    return this.open(options).then((answer) => answer !== null);
  }

  /**
   * Asks the same question but with a field attached, and answers with what
   * was typed - or null if they backed out. Used where the yes has to be
   * accounted for afterwards, such as releasing a result that has not been
   * paid for.
   */
  askWithReason(options: ConfirmOptions & { promptLabel: string }): Promise<string | null> {
    return this.open(options);
  }

  accept(): void {
    const request = this.request();
    const typed = this.reason().trim();

    // A reason that has to be recorded is not optional.
    if (request?.promptLabel && typed.length === 0) return;

    this.settle(request?.promptLabel ? typed : '');
  }

  dismiss(): void {
    this.settle(null);
  }

  private open(options: ConfirmOptions): Promise<string | null> {
    // A second ask while one is open would strand the first caller.
    this.settle(null);
    this.reason.set('');

    this.request.set({
      title: options.title ?? 'Please confirm',
      message: options.message,
      detail: options.detail ?? '',
      confirmLabel: options.confirmLabel ?? 'Confirm',
      cancelLabel: options.cancelLabel ?? 'Cancel',
      tone: options.tone ?? 'danger',
      promptLabel: options.promptLabel ?? '',
      promptPlaceholder: options.promptPlaceholder ?? '',
    });

    return new Promise<string | null>((resolve) => {
      this.resolver = resolve;
    });
  }

  private settle(answer: string | null): void {
    const resolve = this.resolver;
    this.resolver = null;
    this.request.set(null);
    this.reason.set('');
    resolve?.(answer);
  }
}
