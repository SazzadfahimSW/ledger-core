import { Component, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { ContentionResult } from '../../core/models';
import { MoneyPipe } from '../money.pipe';

@Component({
  selector: 'app-contention-panel',
  imports: [MoneyPipe],
  templateUrl: './contention-panel.html',
  styles: `
    form { display: flex; flex-wrap: wrap; gap: 0.75rem; align-items: end; }
    .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(8rem, 1fr)); gap: 1rem; margin-top: 1.25rem; }
    .stat { display: grid; gap: 0.25rem; }
    .stat strong { font-size: 1.15rem; }
  `
})
export class ContentionPanel {
  private readonly api = inject(Api);

  readonly slug = input.required<string>();
  readonly canWrite = input(false);
  readonly finished = output<void>();

  readonly strategies = ['RowLock', 'Serializable', 'OptimisticBalance', 'Naive'];

  readonly strategy = signal('RowLock');
  readonly transfers = signal(40);
  readonly concurrency = signal(10);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly result = signal<ContentionResult | null>(null);

  setStrategy(event: Event): void {
    this.strategy.set((event.target as HTMLSelectElement).value);
  }

  setTransfers(event: Event): void {
    this.transfers.set(Number((event.target as HTMLInputElement).value));
  }

  setConcurrency(event: Event): void {
    this.concurrency.set(Number((event.target as HTMLInputElement).value));
  }

  async run(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);

    try {
      this.result.set(await firstValueFrom(this.api.contention(
        this.slug(), this.strategy(), this.transfers(), this.concurrency())));

      this.finished.emit();
    } catch (e: any) {
      this.result.set(null);
      this.error.set(e?.error?.detail ?? 'Seed the workspace before running this.');
    } finally {
      this.busy.set(false);
    }
  }
}