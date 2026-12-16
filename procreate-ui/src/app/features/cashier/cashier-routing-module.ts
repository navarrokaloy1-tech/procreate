import { NgModule } from '@angular/core';
import { RouterModule, Routes } from '@angular/router';
import { VisitForm } from '../visits/pages/visit-form/visit-form';
import { ServicePaymentsComponent } from './pages/service-payments/service-payments';

// The Cashier Desk uses the same batch test-ordering screen as New Consultation
// (a standalone component), so the cashier can register one or many patients at
// once. Routed under /app/cashier, so the breadcrumb stays "Cashier Desk".
const routes: Routes = [
  { path: '', component: VisitForm },
  // Where the counter settles what a patient owes, line by line. Under the
  // same prefix as the desk, so the breadcrumb reads Cashier Desk > Payments.
  { path: 'payments', component: ServicePaymentsComponent }
];

@NgModule({
  imports: [RouterModule.forChild(routes)],
  exports: [RouterModule]
})
export class CashierRoutingModule {}
