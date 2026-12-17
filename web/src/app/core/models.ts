export interface User {
  userId: string;
  email: string;
}

export interface Workspace {
  workspaceId: string;
  slug: string;
  name: string;
  kind: 'personal' | 'shared';
  role: 'owner' | 'editor' | 'viewer';
}

export interface KindTotal {
  kind: string;
  accounts: number;
  balanceMinor: number;
}

export interface Summary {
  workspace: { slug: string; role: string; canWrite: boolean };
  accounts: number;
  entries: number;
  totals: KindTotal[];
}

export interface DailyActivity {
  day: string;
  entries: number;
  volumeMinor: number;
}

export interface Account {
  id: string;
  code: string;
  name: string;
  kind: string;
  currency: string;
  balanceMinor: number;
}

export interface EntryLine {
  entryId: string;
  occurredAt: string;
  description: string;
  amountMinor: number;
  currency: string;
}

export interface Page<T> {
  items: T[];
  nextCursor: string | null;
}

export interface ContentionResult {
  strategy: string;
  attempted: number;
  succeeded: number;
  refused: number;
  gaveUp: number;
  elapsedMs: number;
  serializationRetries: number;
  versionConflicts: number;
  startingBalanceMinor: number;
  amountMinor: number;
  sourceBalanceMinor: number;
  sinkBalanceMinor: number;
}

export interface Drift {
  accountId: string;
  storedMinor: number;
  computedMinor: number;
}