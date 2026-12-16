import { Component, effect, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Account, EntryLine } from '../../core/models';
import { MoneyPipe } from '../money.pipe';
import { DatePipe } from '@angular/common';

@Component({
  selector: 'app-entries-panel',
  imports: [MoneyPipe, DatePipe],
  templateUrl: './entries-panel.html',
  styles: `
    .close { background: none; border: 0; color: var(--muted); font: inherit; cursor: pointer; }
  `
})
export class EntriesPanel {
  private readonly api = inject(Api);

  readonly slug = input.required<string>();
  readonly account = input.required<Account>();
  readonly closed = output<void>();

  readonly entries = signal<EntryLine[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly loading = signal(false);

  constructor() {
    effect(() => {
      const account = this.account();
      if (account) void this.load(account.id);
    });
  }

  private async load(accountId: string): Promise<void> {
    this.loading.set(true);

    try {
      const page = await firstValueFrom(this.api.entries(this.slug(), accountId));
      this.entries.set(page.items);
      this.cursor.set(page.nextCursor);
    } finally {
      this.loading.set(false);
    }
  }

  async loadMore(): Promise<void> {
    const cursor = this.cursor();
    if (!cursor) return;

    const page = await firstValueFrom(
      this.api.entries(this.slug(), this.account().id, cursor));

    this.entries.update(current => [...current, ...page.items]);
    this.cursor.set(page.nextCursor);
  }
}