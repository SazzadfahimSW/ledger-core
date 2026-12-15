import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  Account, ContentionResult, DailyActivity, EntryLine,
  Page, Summary, User, Workspace, Drift
} from './models';

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  signup(email: string, password: string): Observable<User> {
    return this.http.post<User>('/auth/signup', { email, password });
  }

  login(email: string, password: string): Observable<User> {
    return this.http.post<User>('/auth/login', { email, password });
  }

  logout(): Observable<void> {
    return this.http.post<void>('/auth/logout', {});
  }

  me(): Observable<User> {
    return this.http.get<User>('/auth/me');
  }

  workspaces(): Observable<Workspace[]> {
    return this.http.get<Workspace[]>('/workspaces');
  }

  summary(slug: string): Observable<Summary> {
    return this.http.get<Summary>(`/workspaces/${slug}/summary`);
  }

  activity(slug: string, days = 30): Observable<DailyActivity[]> {
    return this.http.get<DailyActivity[]>(
      `/workspaces/${slug}/activity`, { params: new HttpParams().set('days', days) });
  }

  accounts(slug: string, cursor?: string | null, limit = 25): Observable<Page<Account>> {
    let params = new HttpParams().set('limit', limit);
    if (cursor) params = params.set('cursor', cursor);

    return this.http.get<Page<Account>>(`/workspaces/${slug}/accounts`, { params });
  }

  entries(
    slug: string, accountId: string, cursor?: string | null, limit = 25
  ): Observable<Page<EntryLine>> {
    let params = new HttpParams().set('limit', limit);
    if (cursor) params = params.set('cursor', cursor);

    return this.http.get<Page<EntryLine>>(
      `/workspaces/${slug}/accounts/${accountId}/entries`, { params });
  }

  createAccount(
    slug: string, code: string, name: string, kind: string, currency: string
  ): Observable<{ id: string }> {
    return this.http.post<{ id: string }>(
      `/workspaces/${slug}/accounts`, { code, name, kind, currency });
  }

  transfer(
    slug: string, idempotencyKey: string,
    fromAccountId: string, toAccountId: string, currency: string, amountMinor: number
  ): Observable<{ id: string; replayed: boolean }> {
    return this.http.post<{ id: string; replayed: boolean }>(
      `/workspaces/${slug}/transfers`,
      { idempotencyKey, fromAccountId, toAccountId, currency, amountMinor });
  }

  reconciliation(slug: string): Observable<{ balanced: boolean; drift: Drift[] }> {
    return this.http.get<{ balanced: boolean; drift: Drift[] }>(
      `/workspaces/${slug}/reconciliation`);
  }

  seed(slug: string): Observable<{ accountsCreated: number; entriesPosted: number }> {
    return this.http.post<{ accountsCreated: number; entriesPosted: number }>(
      `/workspaces/${slug}/demo/seed`, {});
  }

  contention(
    slug: string, strategy: string, transfers: number, concurrency: number
  ): Observable<ContentionResult> {
    return this.http.post<ContentionResult>(
      `/workspaces/${slug}/demo/contention`, { strategy, transfers, concurrency });
  }
}