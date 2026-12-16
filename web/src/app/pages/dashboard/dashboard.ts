import { Component, computed, effect, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Session } from '../../core/session';
import { Account, DailyActivity, Summary } from '../../core/models';
import { MoneyPipe } from '../../shared/money.pipe';
import { BarChart } from '../../shared/bar-chart/bar-chart';
import { TransferPanel } from '../../shared/transfer-panel/transfer-panel';
import { EntriesPanel } from '../../shared/entries-panel/entries-panel';
import { ContentionPanel } from '../../shared/contention-panel/contention-panel';

@Component({
  selector: 'app-dashboard',
  imports: [MoneyPipe, BarChart, TransferPanel, EntriesPanel, ContentionPanel],
  templateUrl: './dashboard.html',
  styleUrl: './dashboard.css'
})
export class Dashboard {
  private readonly api = inject(Api);
  private readonly router = inject(Router);

  readonly session = inject(Session);

  readonly summary = signal<Summary | null>(null);
  readonly activity = signal<DailyActivity[]>([]);
  readonly accounts = signal<Account[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly balanced = signal<boolean | null>(null);
  readonly selected = signal<Account | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  readonly netAssets = computed(() =>
    this.summary()?.totals
      .filter(t => t.kind === 'asset')
      .reduce((sum, t) => sum + t.balanceMinor, 0) ?? 0);

  readonly isEmpty = computed(() => (this.summary()?.accounts ?? 0) === 0);

  constructor() {
    effect(() => {
      const workspace = this.session.current();
      if (workspace) void this.load(workspace.slug);
    });
  }

  async load(slug: string): Promise<void> {
    this.loading.set(true);
    this.error.set(null);

    try {
      const [summary, activity, accounts, reconciliation] = await Promise.all([
        firstValueFrom(this.api.summary(slug)),
        firstValueFrom(this.api.activity(slug, 30)),
        firstValueFrom(this.api.accounts(slug)),
        firstValueFrom(this.api.reconciliation(slug))
      ]);

      this.summary.set(summary);
      this.activity.set(activity);
      this.accounts.set(accounts.items);
      this.cursor.set(accounts.nextCursor);
      this.balanced.set(reconciliation.balanced);

      const open = this.selected();
      if (open) this.selected.set(accounts.items.find(a => a.id === open.id) ?? null);
    } catch {
      this.error.set('Could not load this workspace.');
    } finally {
      this.loading.set(false);
    }
  }

  async refresh(): Promise<void> {
    const slug = this.session.current()?.slug;
    if (slug) await this.load(slug);
  }

  async loadMore(): Promise<void> {
    const slug = this.session.current()?.slug;
    const cursor = this.cursor();
    if (!slug || !cursor) return;

    const page = await firstValueFrom(this.api.accounts(slug, cursor));

    this.accounts.update(current => [...current, ...page.items]);
    this.cursor.set(page.nextCursor);
  }

  async seed(): Promise<void> {
    const slug = this.session.current()?.slug;
    if (!slug) return;

    this.busy.set(true);

    try {
      await firstValueFrom(this.api.seed(slug));
      await this.load(slug);
    } finally {
      this.busy.set(false);
    }
  }

  select(account: Account): void {
    this.selected.update(current => (current?.id === account.id ? null : account));
  }

  switchWorkspace(event: Event): void {
    this.selected.set(null);
    this.session.select((event.target as HTMLSelectElement).value);
  }

  async signOut(): Promise<void> {
    await this.session.logout();
    await this.router.navigate(['/sign-in']);
  }
}