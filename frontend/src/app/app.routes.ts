import { Routes } from '@angular/router';
import { InvitationRecipient } from './features/invitations/invitation-recipient';
import { Login } from './features/auth/login';
import { Dashboard } from './features/dashboard/dashboard';
import { CalendarPage } from './features/calendar/calendar-page';
import { HouseholdManagement } from './features/households/household-management';
import { authGuard } from './core/guards/auth.guard';

export const routes: Routes = [
  {
    path: '',
    redirectTo: 'dashboard',
    pathMatch: 'full'
  },
  {
    path: 'login',
    component: Login
  },
  {
    path: 'invite',
    component: InvitationRecipient
  },
  {
    path: 'dashboard',
    component: Dashboard,
    canActivate: [authGuard]
  },
  {
    path: 'calendar',
    component: CalendarPage,
    canActivate: [authGuard]
  },
  {
    path: 'households',
    component: HouseholdManagement,
    canActivate: [authGuard]
  },
  {
    path: '**',
    redirectTo: 'dashboard'
  }
];
