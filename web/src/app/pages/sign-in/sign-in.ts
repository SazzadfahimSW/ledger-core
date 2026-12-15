import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Session } from '../../core/session';

@Component({
  selector: 'app-sign-in',
  imports: [FormsModule],
  templateUrl: './sign-in.html',
  styleUrl: './sign-in.css'
})
export class SignIn {
  private readonly session = inject(Session);
  private readonly router = inject(Router);

  readonly mode = signal<'login' | 'signup'>('login');
  readonly email = signal('');
  readonly password = signal('');
  readonly error = signal<string | null>(null);
  readonly busy = signal(false);

  toggle(): void {
    this.mode.update(m => (m === 'login' ? 'signup' : 'login'));
    this.error.set(null);
  }

  async submit(): Promise<void> {
    this.error.set(null);
    this.busy.set(true);

    try {
      if (this.mode() === 'login') {
        await this.session.login(this.email(), this.password());
      } else {
        await this.session.signup(this.email(), this.password());
      }

      await this.router.navigate(['/dashboard']);
    } catch (e: any) {
      this.error.set(e?.error?.error ?? 'Something went wrong. Try again.');
    } finally {
      this.busy.set(false);
    }
  }
}