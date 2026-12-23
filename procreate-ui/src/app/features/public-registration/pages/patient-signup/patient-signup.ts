import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  FormGroup,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { Router } from '@angular/router';
import { Subscription, distinctUntilChanged } from 'rxjs';
import * as QRCode from 'qrcode';
import { ApiService } from '../../../../core/services/api';
import { ComboOption } from '../../../../core/components/combo-select/combo-select';

interface RegisteredPatient {
  id: number;
  patientCode: string;
  firstName: string;
  lastName: string;
  middleName: string;
  /** False when the record saved but a queue ticket could not be issued. */
  queued: boolean;
  queueNumber: number | null;
  queueEntryId: number | null;
  /** Sign-in secret for the card QR. Returned once, on registration only. */
  cardToken: string;
  portalEnabled: boolean;
}

interface CountryOption { code: string; name: string; }
interface RegionOption { code: string; name: string; }
interface ProvinceOption { name: string; }
interface CityOption { name: string; }

/**
 * Public self-registration kiosk. One scrolling page, the same shape and the
 * same required fields as the staff Add Patient sheet so both collect the
 * same record, and it issues a card with a scannable code on success.
 */
@Component({
  selector: 'app-patient-signup',
  standalone: false,
  templateUrl: './patient-signup.html',
  styleUrl: './patient-signup.scss',
})
export class PatientSignup implements OnInit, OnDestroy {
  signupForm: FormGroup;
  isSubmitting = false;
  errorMessage = '';

  registered: RegisteredPatient | null = null;
  registeredAt: Date | null = null;
  /** Data URL of the generated code, rendered on the card. */
  qrDataUrl = '';

  genderOptions = ['Male', 'Female', 'Other'];
  civilStatusOptions = ['Single', 'Married', 'Widowed', 'Separated', 'Divorced'];
  bloodTypeOptions = ['A+', 'A-', 'B+', 'B-', 'AB+', 'AB-', 'O+', 'O-', 'Unknown'];

  countries: CountryOption[] = [];
  regions: RegionOption[] = [];
  provinces: ProvinceOption[] = [];
  cities: CityOption[] = [];
  isLoadingRegions = false;
  isLoadingProvinces = false;
  isLoadingCities = false;

  private isPopulating = false;
  private subs = new Subscription();

  /**
   * Every control in the order it appears on the page, so a failed submit can
   * scroll to the first field that needs attention. The kiosk is one long
   * scrolling form; there is no tab left to switch to.
   */
  private static readonly FIELD_ORDER = [
    'firstName', 'middleName', 'lastName', 'suffix',
    'dateOfBirth', 'gender', 'civilStatus', 'occupation', 'nationality',
    'referralSource', 'referralDetail',
    'contactNumber', 'landline', 'email',
    'address', 'country', 'region', 'province', 'city', 'zipCode',
    'bloodType', 'philHealthNumber', 'seniorCitizenId',
    'pwdId', 'hmoProvider', 'hmoAccountNumber',
    'emergencyContactName', 'emergencyContactRelationship',
    'emergencyContactNumber', 'emergencyContactNotes',
    'password', 'confirmPassword',
  ];

  /** Blank strings rather than null: the API's string columns reject null. */
  private static readonly BLANK = {
    firstName: '', middleName: '', lastName: '', suffix: '',
    dateOfBirth: '', gender: '', civilStatus: '', occupation: '',
    nationality: 'Filipino',
    contactNumber: '', landline: '', email: '', address: '',
    country: 'Philippines', region: '', province: '', city: '', zipCode: '',
    bloodType: '', philHealthNumber: '', seniorCitizenId: '', pwdId: '',
    hmoProvider: '', hmoAccountNumber: '',
    referralSource: '', referralDetail: '',
    emergencyContactName: '', emergencyContactRelationship: '',
    emergencyContactNumber: '', emergencyContactNotes: '',
  };

  constructor(
    private fb: FormBuilder,
    private apiService: ApiService,
    private router: Router,
    private cdr: ChangeDetectorRef
  ) {
    const blank = PatientSignup.BLANK;

    this.signupForm = this.fb.group({
      firstName: [blank.firstName, [Validators.required]],
      middleName: [blank.middleName],
      lastName: [blank.lastName, [Validators.required]],
      suffix: [blank.suffix],
      dateOfBirth: [blank.dateOfBirth, [Validators.required]],
      gender: [blank.gender, [Validators.required]],
      civilStatus: [blank.civilStatus, [Validators.required]],
      occupation: [blank.occupation, [Validators.required]],
      nationality: [blank.nationality, [Validators.required]],
      contactNumber: [blank.contactNumber, [Validators.required]],
      landline: [blank.landline],
      email: [blank.email, [Validators.email]],
      // The whole of the present address is required, so a record always
      // carries somewhere to send a result to.
      address: [blank.address, [Validators.required]],
      country: [blank.country, [Validators.required]],
      region: [blank.region, [Validators.required]],
      province: [blank.province, [Validators.required]],
      city: [blank.city, [Validators.required]],
      zipCode: [blank.zipCode, [Validators.required]],
      bloodType: [blank.bloodType],
      philHealthNumber: [blank.philHealthNumber],
      seniorCitizenId: [blank.seniorCitizenId],
      pwdId: [blank.pwdId],
      hmoProvider: [blank.hmoProvider],
      hmoAccountNumber: [blank.hmoAccountNumber],
      referralSource: [blank.referralSource, [Validators.required]],
      // Only asked for when the source is a person, so it cannot be required.
      referralDetail: [blank.referralDetail],
      emergencyContactName: [blank.emergencyContactName, [Validators.required]],
      emergencyContactRelationship: [
        blank.emergencyContactRelationship,
        [Validators.required],
      ],
      emergencyContactNumber: [blank.emergencyContactNumber, [Validators.required]],
      emergencyContactNotes: [blank.emergencyContactNotes],

      // Portal sign-in. Optional: a walk-in can register without an account
      // and have one set up at the desk later.
      password: ['', [Validators.minLength(8)]],
      confirmPassword: [''],
    }, { validators: PatientSignup.passwordsMatch });
  }

  /**
   * A confirmation that does not match is a typo in a field the patient
   * cannot read back, so it is caught here rather than at the API.
   */
  private static passwordsMatch(group: AbstractControl): ValidationErrors | null {
    const password = group.get('password')?.value ?? '';
    const confirm = group.get('confirmPassword')?.value ?? '';
    return password === confirm ? null : { passwordMismatch: true };
  }

  get wantsAccount(): boolean {
    return !!this.signupForm.get('password')?.value;
  }

  get passwordMismatch(): boolean {
    return this.signupForm.hasError('passwordMismatch') &&
      !!this.signupForm.get('confirmPassword')?.touched;
  }

  ngOnInit(): void {
    this.subs.add(
      this.signupForm.get('country')!.valueChanges
        .pipe(distinctUntilChanged())
        .subscribe((v) => this.handleCountryChange(v ?? ''))
    );
    this.subs.add(
      this.signupForm.get('region')!.valueChanges
        .pipe(distinctUntilChanged())
        .subscribe((v) => this.handleRegionChange(v ?? ''))
    );
    this.subs.add(
      this.signupForm.get('province')!.valueChanges
        .pipe(distinctUntilChanged())
        .subscribe((v) => this.handleProvinceChange(v ?? ''))
    );

    this.loadCountries();
    this.loadRegions(PatientSignup.BLANK.country);
  }

  ngOnDestroy(): void {
    this.subs.unsubscribe();
  }

  get f() {
    return this.signupForm.controls;
  }

  readonly referralSources = ['', 'Doctor', 'Another Patient', 'Social Media', 'Walk-in'];

  /** Label for the conditional referrer field, or '' to hide it. */
  get referralDetailLabel(): string {
    switch (this.signupForm?.get('referralSource')?.value) {
      case 'Doctor': return "Referring doctor's name";
      case 'Another Patient': return "Referring patient's name";
      default: return '';
    }
  }

  /**
   * Brings the first field that still needs filling into view.
   *
   * On a phone this form is several screens long, so a submit that fails
   * without moving the page looks to the patient like a button that does
   * nothing. Each control's id matches its name, the combo-selects included.
   */
  private revealFirstInvalid(): void {
    const name = PatientSignup.FIELD_ORDER.find(
      (control) => this.signupForm.get(control)?.invalid
    );
    if (!name) return;

    // Flush first. Marking the form touched adds a message under every field
    // that needs one, and each of those makes the page taller above the one
    // we are scrolling to — so measuring before they render aims at where the
    // field used to be.
    this.cdr.detectChanges();

    setTimeout(() => {
      const field = document.getElementById(name);
      if (!field) return;

      // Instant, not smooth: a smooth scroll is an animation that anything
      // touching the scroll position afterwards can cut short, which left the
      // page parked between the two.
      field.scrollIntoView({ block: 'center' });
      field.focus({ preventScroll: true });
    });
  }

  // ----------------------------------------------------------
  // Address cascade
  // ----------------------------------------------------------

  get countryOptions(): ComboOption[] {
    return this.countries.map((c) => ({ value: c.name, label: c.name }));
  }

  get regionOptions(): ComboOption[] {
    return this.regions.map((r) => ({ value: r.name, label: r.name }));
  }

  get provinceOptions(): ComboOption[] {
    return this.provinces.map((p) => ({ value: p.name, label: p.name }));
  }

  get cityOptions(): ComboOption[] {
    return this.cities.map((c) => ({ value: c.name, label: c.name }));
  }

  get hasCountry(): boolean {
    return !!this.signupForm.get('country')?.value;
  }

  get selectedRegion(): string {
    return this.signupForm.get('region')?.value ?? '';
  }

  get regionIsFreeText(): boolean {
    return this.hasCountry && !this.isLoadingRegions && this.regions.length === 0;
  }

  get provinceIsFreeText(): boolean {
    return this.regionIsFreeText;
  }

  private handleCountryChange(country: string): void {
    if (this.isPopulating) return;
    this.setQuietly({ region: '', province: '', city: '' });
    this.provinces = [];
    this.cities = [];
    this.loadRegions(country);
  }

  private handleRegionChange(region: string): void {
    if (this.isPopulating) return;
    this.setQuietly({ province: '', city: '' });
    this.cities = [];
    this.loadProvinces(this.signupForm.get('country')?.value ?? '', region);
  }

  private handleProvinceChange(province: string): void {
    if (this.isPopulating) return;
    this.setQuietly({ city: '' });
    this.loadCities(this.signupForm.get('country')?.value ?? '', province);
  }

  private setQuietly(values: Record<string, string>): void {
    this.signupForm.patchValue(values, { emitEvent: false });
  }

  private loadCountries(): void {
    this.apiService.get<CountryOption[]>('locations/countries').subscribe({
      next: (countries) => {
        this.countries = countries;
        this.cdr.markForCheck();
      },
      error: () => this.cdr.markForCheck(),
    });
  }

  private loadRegions(country: string): void {
    if (!country) {
      this.regions = [];
      return;
    }
    this.isLoadingRegions = true;
    this.apiService.get<RegionOption[]>('locations/regions', { country }).subscribe({
      next: (regions) => {
        this.regions = regions;
        this.isLoadingRegions = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.regions = [];
        this.isLoadingRegions = false;
        this.cdr.markForCheck();
      },
    });
  }

  private loadProvinces(country: string, region: string): void {
    if (!country || !region) {
      this.provinces = [];
      return;
    }
    this.isLoadingProvinces = true;
    this.apiService.get<ProvinceOption[]>('locations/provinces', { country, region }).subscribe({
      next: (provinces) => {
        this.provinces = provinces;
        this.isLoadingProvinces = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.provinces = [];
        this.isLoadingProvinces = false;
        this.cdr.markForCheck();
      },
    });
  }

  private loadCities(country: string, province: string): void {
    if (!country || !province) {
      this.cities = [];
      return;
    }
    this.isLoadingCities = true;
    this.apiService.get<CityOption[]>('locations/cities', { country, province }).subscribe({
      next: (cities) => {
        this.cities = cities;
        this.isLoadingCities = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.cities = [];
        this.isLoadingCities = false;
        this.cdr.markForCheck();
      },
    });
  }

  // ----------------------------------------------------------
  // Card
  // ----------------------------------------------------------

  /**
   * The real reception-queue ticket.
   *
   * This used to slice the tail off the patient code, which looked like a
   * queue number but had nothing to do with the queue — the kiosk never
   * enqueued anyone, so reception stayed empty while the card claimed
   * otherwise.
   */
  get queueNumber(): string {
    return this.registered?.queueNumber != null
      ? String(this.registered.queueNumber)
      : '';
  }

  get wasQueued(): boolean {
    return !!this.registered?.queued;
  }

  get fullName(): string {
    if (!this.registered) return '';
    return [this.registered.firstName, this.registered.middleName, this.registered.lastName]
      .filter((part) => part && part.trim())
      .join(' ');
  }

  /**
   * Encodes the card secret, not the patient details.
   *
   * A card can be photographed by anyone who sees it, so a name, birth date or
   * contact number in the payload would hand medical-adjacent data to whoever
   * scans it. It carries CardToken rather than the patient code for a second
   * reason: codes run in sequence, so a card holding one could be guessed by
   * counting, and a guessed card would pull up a stranger's chart.
   *
   * The card is not a way in — signing in is single sign-on or a password.
   * This is what a doctor, med-tech, nurse or cashier scans to find the file.
   */
  private qrPayload(cardToken: string): string {
    return 'procreate-card:' + cardToken;
  }

  private async renderQr(cardToken: string): Promise<void> {
    try {
      this.qrDataUrl = await QRCode.toDataURL(this.qrPayload(cardToken), {
        errorCorrectionLevel: 'M',
        margin: 1,
        width: 320,
        color: { dark: '#0B4F6C', light: '#FFFFFF' },
      });
    } catch {
      // Registration itself succeeded; the code is a convenience, so a failure
      // here must not present as a failed registration.
      this.qrDataUrl = '';
    }
    this.cdr.markForCheck();
  }

  submit(): void {
    if (this.signupForm.invalid) {
      this.signupForm.markAllAsTouched();
      // Set before revealing: the banner is one more thing that grows the
      // page above the field being scrolled to.
      this.errorMessage = 'Please complete the required fields.';
      this.revealFirstInvalid();
      return;
    }

    this.isSubmitting = true;
    this.errorMessage = '';

    // The password is not part of the patient record, so it travels beside it.
    const { password, confirmPassword, ...record } = this.signupForm.value;

    // A referrer name only belongs to Doctor / Another Patient.
    if (!this.referralDetailLabel) record.referralDetail = '';

    this.apiService
      .post<RegisteredPatient>('patients/self-register', { patient: record, password })
      .subscribe({
        next: (patient) => {
          this.registered = patient;
          this.registeredAt = new Date();
          this.isSubmitting = false;
          this.cdr.markForCheck();
          void this.renderQr(patient.cardToken);
        },
        error: (err) => {
          this.errorMessage =
            err?.error?.message || 'Registration failed. Please call a staff member for help.';
          this.isSubmitting = false;
          this.cdr.markForCheck();
        },
      });
  }

  registerAnother(): void {
    this.registered = null;
    this.registeredAt = null;
    this.qrDataUrl = '';
    this.errorMessage = '';

    this.isPopulating = true;
    this.signupForm.reset(PatientSignup.BLANK);
    this.isPopulating = false;

    this.provinces = [];
    this.cities = [];
    this.loadRegions(PatientSignup.BLANK.country);
    this.cdr.markForCheck();
  }

  printCard(): void {
    document.body.classList.add('printing-slip');

    const cleanup = () => {
      document.body.classList.remove('printing-slip');
      window.removeEventListener('afterprint', cleanup);
    };

    window.addEventListener('afterprint', cleanup);
    window.print();
    setTimeout(cleanup, 1000);
  }

  /**
   * Back to the patient sign-in the kiosk arrived from. This screen used to
   * offer a way through to the staff login instead, which is not where anyone
   * standing at a public kiosk needs to go.
   */
  goBack(): void {
    this.router.navigate(['/portal/login']);
  }
}
