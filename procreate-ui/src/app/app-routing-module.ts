import { NgModule } from '@angular/core';
import { RouterModule, Routes } from '@angular/router';
import { LoginComponent } from './core/pages/login/login';
import { SsoCallbackComponent } from './core/pages/sso-callback/sso-callback';
import { LayoutComponent } from './core/components/layout/layout';
import { AuthGuard } from './core/guards/auth-guard';
import { PasswordChangeGuard } from './core/guards/password-change-guard';
import { ChangePasswordComponent } from './core/pages/change-password/change-password';

const routes: Routes = [
  {
    path: 'login',
    component: LoginComponent
  },
  {
    // Outside /app on purpose: an account still on its temporary password has
    // no console to show this in, and the page is the one thing it may reach.
    path: 'change-password',
    component: ChangePasswordComponent,
    canActivate: [PasswordChangeGuard]
  },
  {
    // Where the identity provider returns the browser. Outside both the
    // staff and portal areas, because at this point we do not yet know
    // which of the two the session belongs to.
    path: 'auth/callback',
    component: SsoCallbackComponent
  },
  {
    path: 'portal',
    loadChildren: () =>
      import('./features/patient-portal/patient-portal-module').then(m => m.PatientPortalModule)
  },
  {
    path: 'queue-display',
    loadChildren: () =>
      import('./features/queue-display/queue-display-module').then(m => m.QueueDisplayModule)
  },
  {
    path: 'register',
    loadChildren: () =>
      import('./features/public-registration/public-registration-module').then(
        m => m.PublicRegistrationModule
      )
  },
  {
    path: 'app',
    component: LayoutComponent,
    canActivate: [AuthGuard],
    children: [
      {
        path: 'cashier',
        loadChildren: () =>
          import('./features/cashier/cashier-module').then(m => m.CashierModule)
      },
      {
        path: 'orders',
        loadChildren: () =>
          import('./features/orders/orders-module').then(m => m.OrdersModule)
      },
      {
        path: 'dashboard',
        loadChildren: () =>
          import('./features/dashboard/dashboard-module').then(m => m.DashboardModule)
      },
      {
        path: 'appointments',
        loadChildren: () =>
          import('./features/appointments/appointments-module').then(m => m.AppointmentsModule)
      },
      {
        path: 'reception-queue',
        loadChildren: () =>
          import('./features/reception/reception-module').then(m => m.ReceptionModule)
      },
      {
        path: 'services',
        loadChildren: () =>
          import('./features/services/services-module').then(m => m.ServicesModule)
      },
      {
        path: 'inventory',
        loadChildren: () =>
          import('./features/inventory/inventory-module').then(m => m.InventoryModule)
      },
      {
        path: 'test-panels',
        loadChildren: () =>
          import('./features/test-panels/test-panels-module').then(m => m.TestPanelsModule)
      },
      {
        path: 'users',
        loadChildren: () =>
          import('./features/user-management/user-management-module').then(
            m => m.UserManagementModule
          )
      },
      {
        path: 'custom-roles',
        loadChildren: () =>
          import('./features/custom-roles/custom-roles-module').then(
            m => m.CustomRolesModule
          )
      },
      {
        path: 'login-activity',
        loadChildren: () =>
          import('./features/login-activity/login-activity-module').then(
            m => m.LoginActivityModule
          )
      },
      {
        path: 'doctors',
        loadChildren: () =>
          import('./features/doctors/doctors-module').then(m => m.DoctorsModule)
      },
      {
        path: 'medical-records',
        loadChildren: () =>
          import('./features/medical-records/medical-records-module').then(
            m => m.MedicalRecordsModule
          )
      },
      {
        path: 'patients',
        loadChildren: () =>
          import('./features/patients/patients-module').then(m => m.PatientsModule)
      },
      {
        path: 'visits',
        loadChildren: () =>
          import('./features/visits/visits-module').then(m => m.VisitsModule)
      },
      {
        path: 'lab-results',
        loadChildren: () =>
          import('./features/lab-results/lab-results-module').then(m => m.LabResultsModule)
      },
      {
        path: 'billing',
        loadChildren: () =>
          import('./features/billing/billing-module').then(m => m.BillingModule)
      },
      {
        path: 'reports',
        loadChildren: () =>
          import('./features/reports/reports-module').then(m => m.ReportsModule)
      },
      {
        path: '',
        redirectTo: 'dashboard',
        pathMatch: 'full'
      }
    ]
  },
  {
    path: '',
    redirectTo: '/app/dashboard',
    pathMatch: 'full'
  },
  {
    path: '**',
    redirectTo: '/app/dashboard'
  }
];

@NgModule({
  imports: [RouterModule.forRoot(routes)],
  exports: [RouterModule]
})
export class AppRoutingModule { }
