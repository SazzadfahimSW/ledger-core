import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Api } from './api';
import { User, Workspace } from './models';

@Injectable({ providedIn: 'root' })
export class Session {
  private readonly api = inject(Api);

  readonly user = signal<User | null>(null);
  readonly workspaces = signal<Workspace[]>([]);
  readonly current = signal<Workspace | null>(null);
  readonly ready = signal(false);

  readonly signedIn = computed(() => this.user() !== null);
  readonly canWrite = computed(() => {
    const role = this.current()?.role;
    return role === 'owner' || role === 'editor';
  });

  async restore(): Promise<void> {
    if (this.ready()) return;

    try {
      this.user.set(await firstValueFrom(this.api.me()));
      await this.loadWorkspaces();
    } catch {
      this.user.set(null);
    } finally {
      this.ready.set(true);
    }
  }

  async signup(email: string, password: string): Promise<void> {
    this.user.set(await firstValueFrom(this.api.signup(email, password)));
    await this.loadWorkspaces();
  }

  async login(email: string, password: string): Promise<void> {
    this.user.set(await firstValueFrom(this.api.login(email, password)));
    await this.loadWorkspaces();
  }

  async logout(): Promise<void> {
    await firstValueFrom(this.api.logout());
    this.user.set(null);
    this.workspaces.set([]);
    this.current.set(null);
  }

  select(slug: string): void {
    const match = this.workspaces().find(w => w.slug === slug);
    if (match) this.current.set(match);
  }

  private async loadWorkspaces(): Promise<void> {
    const all = await firstValueFrom(this.api.workspaces());
    this.workspaces.set(all);
    this.current.set(all.find(w => w.kind === 'personal') ?? all[0] ?? null);
  }
}