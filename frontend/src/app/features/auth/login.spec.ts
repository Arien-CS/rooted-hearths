import { TestBed, ComponentFixture } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { vi } from 'vitest';

import { Login } from './login';
import { AuthService } from '../../core/services/auth.service';

describe('Login', () => {
  let fixture: ComponentFixture<Login>;

  const login = vi.fn();
  const navigateByUrl = vi.fn();

  beforeEach(async () => {
    login.mockReset();
    navigateByUrl.mockReset();
    navigateByUrl.mockResolvedValue(true);

    await TestBed.configureTestingModule({
      imports: [Login],

      providers: [
        {
          provide: AuthService,
          useValue: { login }
        },
        {
          provide: Router,
          useValue: { navigateByUrl }
        }
      ]
    }).compileComponents();

    fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
  });

  function fillForm(email: string, password: string): void {
    const root: HTMLElement = fixture.nativeElement;

    const emailInput =
      root.querySelector<HTMLInputElement>('#email')!;

    const passwordInput =
      root.querySelector<HTMLInputElement>('#password')!;

    emailInput.value = email;
    emailInput.dispatchEvent(new Event('input'));

    passwordInput.value = password;
    passwordInput.dispatchEvent(new Event('input'));

    fixture.detectChanges();
  }

  function submitForm(): void {
    const root: HTMLElement = fixture.nativeElement;

    root.querySelector('form')!.dispatchEvent(
      new Event('submit', {
        bubbles: true,
        cancelable: true
      })
    );

    fixture.detectChanges();
  }

  it('should render the login form', () => {
    const root: HTMLElement = fixture.nativeElement;

    expect(root.querySelector('#email')).toBeTruthy();
    expect(root.querySelector('#password')).toBeTruthy();

    expect(
      root.querySelector<HTMLInputElement>('#password')?.type
    ).toBe('password');
  });

  it('should reject invalid form input', () => {
    submitForm();

    expect(login).not.toHaveBeenCalled();
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('should navigate to the dashboard after login', () => {
    login.mockReturnValue(
      of({ userId: 'test-user-id' })
    );

    fillForm(
      'test@example.test',
      'FictionalTestPassword'
    );

    submitForm();

    expect(login).toHaveBeenCalledWith(
      'test@example.test',
      'FictionalTestPassword'
    );

    expect(navigateByUrl)
      .toHaveBeenCalledWith('/dashboard');
  });

  it('should display an error for invalid credentials', () => {
    login.mockReturnValue(
      throwError(() => new HttpErrorResponse({
        status: 401
      }))
    );

    fillForm(
      'test@example.test',
      'IncorrectPassword'
    );

    submitForm();

    const root: HTMLElement = fixture.nativeElement;

    expect(root.textContent)
      .toContain('Unable to sign in.');

    expect(navigateByUrl).not.toHaveBeenCalled();

    expect(
      root.querySelector<HTMLInputElement>('#password')?.value
    ).toBe('');
  });
});