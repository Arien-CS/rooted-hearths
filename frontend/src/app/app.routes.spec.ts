import { routes } from './app.routes';
import { authGuard } from './core/guards/auth.guard';
import { Dashboard } from './features/dashboard/dashboard';
import { HouseholdManagement } from './features/households/household-management';

describe('Household navigation routes', () => {
  it('should protect both pages with the authentication guard', () => {
    expect(routes.find(route => route.path === 'dashboard'))
      .toMatchObject({ component: Dashboard, canActivate: [authGuard] });

    expect(routes.find(route => route.path === 'households'))
      .toMatchObject({ component: HouseholdManagement, canActivate: [authGuard] });
  });
});
