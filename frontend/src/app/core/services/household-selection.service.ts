import { Injectable } from '@angular/core';

@Injectable({
  providedIn: 'root'
})
export class HouseholdSelectionService {
  getSelection(userId: string): string | null {
    try {
      return localStorage.getItem(this.key(userId));
    } catch {
      // Browser storage can be unavailable or blocked.
      return null;
    }
  }

  saveSelection(userId: string, householdId: string): void {
    try {
      localStorage.setItem(this.key(userId), householdId);
    } catch {
      // Selection still works for the current dashboard.
    }
  }

  clearSelection(userId: string): void {
    try {
      localStorage.removeItem(this.key(userId));
    } catch {
      // A blocked storage operation must not prevent logout.
    }
  }

  private key(userId: string): string {
    return `rooted-hearths.household-selection:${userId}`;
  }
}
