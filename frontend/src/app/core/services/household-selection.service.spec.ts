import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { HouseholdSelectionService } from './household-selection.service';

describe('HouseholdSelectionService', () => {
  let service: HouseholdSelectionService;
  const firstUser = 'selection-test-user-one';
  const secondUser = 'selection-test-user-two';
  const household = 'selection-test-household';

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(HouseholdSelectionService);
    service.clearSelection(firstUser);
    service.clearSelection(secondUser);
  });

  afterEach(() => {
    service.clearSelection(firstUser);
    service.clearSelection(secondUser);
  });

  it('should retain a selection after the service is recreated', () => {
    expect(service.getSelection(firstUser)).toBeNull();

    service.saveSelection(firstUser, household);
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({});
    service = TestBed.inject(HouseholdSelectionService);

    expect(service.getSelection(firstUser)).toBe(household);
  });

  it('should keep household selections isolated by account', () => {
    service.saveSelection(firstUser, household);
    expect(service.getSelection(secondUser)).toBeNull();

    service.saveSelection(secondUser, 'other-household-id');
    expect(service.getSelection(firstUser)).toBe(household);
    expect(service.getSelection(secondUser)).toBe('other-household-id');
  });

  it('should clear the requested account without clearing another account', () => {
    service.saveSelection(firstUser, household);
    service.saveSelection(secondUser, 'other-household-id');

    service.clearSelection(firstUser);

    expect(service.getSelection(firstUser)).toBeNull();
    expect(service.getSelection(secondUser)).toBe('other-household-id');
  });

  it('should tolerate unavailable browser storage', () => {
    const getItem = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('Storage unavailable');
    });
    const setItem = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('Storage unavailable');
    });
    const removeItem = vi.spyOn(Storage.prototype, 'removeItem').mockImplementation(() => {
      throw new Error('Storage unavailable');
    });

    try {
      expect(service.getSelection(firstUser)).toBeNull();
      expect(() => service.saveSelection(firstUser, household)).not.toThrow();
      expect(() => service.clearSelection(firstUser)).not.toThrow();
    } finally {
      getItem.mockRestore();
      setItem.mockRestore();
      removeItem.mockRestore();
    }
  });
});
