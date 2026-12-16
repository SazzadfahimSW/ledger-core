import { Component, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Account } from '../../core/models';
import { MoneyPipe } from '../money.pipe';

@Component({
  selector: 'app-transfer-panel',
  imports: [MoneyPipe],
  templateUrl: './transfer-panel.html',
  styles: `
    form { display: grid; grid-template-columns: 1fr 1fr auto auto; gap: 0.75rem; align-items: end; }
    @media (max-width: 40rem) { form { grid-template-columns: 1fr; } }
    .outcome { margin-top: 1rem; display: grid; gap: 0.4rem; font-size: 0.875rem; }
    code { font-size: 0.8125rem; color: var(--muted); }
  `
})
export class TransferPanel {
  private readonly api = inject(Api);

  readonly slug = input.required<string>();
  readonly accounts = input<Account[]>([]);
  readonly canWrite = input(false);
  readonly posted = output<void>();

  readonly from = signal('');
  readonly to = signal('');
  readonly amount = signal('25.00');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly lastKey = signal<string | null>(null);
  readonly outcome = signal<{ id: string; replayed: boolean } | null>(null);

  pick(which: 'from' | 'to', event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    which === 'from' ? this.from.set(value) : this.to.set(value);
  }

  setAmount(event: Event): void {
    this.amount.set((event.target as HTMLInputElement).value);
  }

  async send(reuseKey: boolean): Promise<void> {
    const from = this.from();
    const to = this.to();

    if (!from || !to || from === to) {
      this.error.set('Choose two different accounts.');
      return;
    }

    const minor = Math.round(Number(this.amount()) * 100);

    if (!Number.isFinite(minor) || minor <= 0) {
      this.error.set('Enter an amount greater than zero.');
      return;
    }

    const key = reuseKey ? this.lastKey()! : crypto.randomUUID();

    this.busy.set(true);
    this.error.set(null);

    try {
      const result = await firstValueFrom(
        this.api.transfer(this.slug(), key, from, to, 'USD', minor));

      this.lastKey.set(key);
      this.outcome.set(result);
      this.posted.emit();
    } catch (e: any) {
      this.outcome.set(null);
      this.error.set(e?.error?.detail ?? e?.error?.title ?? 'The transfer was rejected.');
    } finally {
      this.busy.set(false);
    }
  }
}