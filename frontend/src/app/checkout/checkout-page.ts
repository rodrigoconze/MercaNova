import { CurrencyPipe, DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { CartLine } from '../core/api/cart.models';
import { CartStore } from '../core/api/cart.service';
import { CatalogService } from '../core/api/catalog.service';
import { CheckoutPreview, CheckoutRequest, FulfillmentMethod } from '../core/api/checkout.models';
import { CheckoutService } from '../core/api/checkout.service';
import { ApiError, toApiError } from '../core/errors';
import { newUuid } from '../core/session';
import { Button } from '../shared/button';
import { ErrorAlert } from '../shared/error-alert';
import { Spinner } from '../shared/spinner';
import { ToastService } from '../shared/toast.service';
import { lineIssueText } from '../cart/line-issue';
import { REFRESH_PREVIEW_CODES } from './preview-refresh-codes';

/** Ruta del campo en el JSON (errores 422 del backend) → nombre del control del formulario. */
const FIELD_CONTROLS: Record<string, string> = {
  'customer.fullName': 'fullName',
  'customer.email': 'email',
  'customer.phone': 'phone',
  'fulfillment.method': 'method',
  'fulfillment.shippingAddress.street': 'street',
  'fulfillment.shippingAddress.city': 'city',
  'fulfillment.shippingAddress.department': 'department',
  'fulfillment.shippingAddress.notes': 'notes',
  'fulfillment.pickupWarehouseId': 'pickupWarehouseId',
};

type Step = 'form' | 'review';

@Component({
  selector: 'app-checkout-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, DatePipe, Spinner, ErrorAlert, Button],
  templateUrl: './checkout-page.html',
})
export class CheckoutPage implements OnInit {
  private readonly router = inject(Router);
  private readonly cartStore = inject(CartStore);
  private readonly checkout = inject(CheckoutService);
  private readonly toast = inject(ToastService);
  protected readonly guided = inject(ActivatedRoute).snapshot.queryParamMap.get('guided') === '1';
  protected readonly contactStep = signal(this.guided);

  protected readonly warehouses = inject(CatalogService).warehouses();
  protected readonly pickupWarehouses = computed(() =>
    this.warehouses.hasValue() ? this.warehouses.value().filter((w) => w.pickupEnabled) : [],
  );

  protected readonly step = signal<Step>('form');
  protected readonly cartLoaded = signal(false);
  protected readonly cartEmpty = computed(
    () => this.cartLoaded() && this.cartStore.cart().lines.length === 0,
  );
  protected readonly preview = signal<CheckoutPreview | null>(null);
  protected readonly loadingPreview = signal(false);
  protected readonly confirming = signal(false);
  protected readonly error = signal<ApiError | null>(null);
  protected readonly issueText = lineIssueText;

  /** Idempotency-Key del intento de confirmación en curso; se reutiliza solo si el intento no tuvo respuesta. */
  private attemptKey: string | null = null;

  protected readonly form = inject(NonNullableFormBuilder).group({
    fullName: ['', [Validators.required, Validators.minLength(2), Validators.maxLength(120)]],
    email: ['', [Validators.required, Validators.email, Validators.maxLength(254)]],
    phone: ['', [Validators.required, Validators.pattern(/^(?=(?:\D*\d){6})[\d\s+()-]{6,30}$/)]],
    method: ['SHIPPING' as FulfillmentMethod, Validators.required],
    street: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(200)]],
    city: ['', Validators.maxLength(100)],
    department: ['', Validators.maxLength(100)],
    notes: ['', Validators.maxLength(500)],
    pickupWarehouseId: [{ value: '', disabled: true }, Validators.required],
  });

  constructor() {
    // Envío pide dirección; retiro pide sucursal. Los controles que no aplican se deshabilitan.
    this.form.controls.method.valueChanges.subscribe((method) => this.applyMethod(method));
  }

  ngOnInit(): void {
    this.cartStore.load().subscribe({
      next: () => this.cartLoaded.set(true),
      error: (err) => {
        this.cartLoaded.set(true);
        this.error.set(toApiError(err));
      },
    });
  }

  protected isPickup(): boolean {
    return this.form.controls.method.value === 'PICKUP';
  }

  /** Mensaje de error de un control: primero el del backend, después el de la validación local. */
  protected fieldError(name: keyof typeof this.form.controls): string | null {
    const control = this.form.controls[name];
    if (!control.errors || !(control.touched || control.dirty)) {
      return null;
    }
    if (control.errors['server']) {
      return control.errors['server'] as string;
    }
    if (control.errors['required']) {
      return 'Este dato es obligatorio.';
    }
    if (control.errors['email']) {
      return 'Ingresá un email válido.';
    }
    if (control.errors['pattern']) {
      return 'Ingresá al menos 6 dígitos (se admiten espacios, +, - y paréntesis).';
    }
    if (control.errors['minlength']) {
      return `Ingresá al menos ${control.errors['minlength'].requiredLength} caracteres.`;
    }
    if (control.errors['maxlength']) {
      return `Admite hasta ${control.errors['maxlength'].requiredLength} caracteres.`;
    }
    return 'Revisá este dato.';
  }

  protected submit(): void {
    if (this.contactStep()) {
      const contact = [this.form.controls.fullName, this.form.controls.email, this.form.controls.phone];
      contact.forEach((control) => control.markAsTouched());
      if (contact.every((control) => control.valid)) {
        this.error.set(null);
        this.contactStep.set(false);
      }
      return;
    }

    this.form.markAllAsTouched();
    if (this.form.invalid) {
      return;
    }
    this.requestPreview();
  }

  /** En retiro, cambia a una sucursal que sí tiene stock y pide un resumen nuevo. */
  protected pickAt(warehouseId: string): void {
    this.form.controls.pickupWarehouseId.setValue(warehouseId);
    this.requestPreview();
  }

  protected edit(): void {
    this.error.set(null);
    this.contactStep.set(this.guided);
    this.step.set('form');
  }

  protected editContact(): void {
    this.error.set(null);
    this.contactStep.set(true);
  }

  /** Confirmación explícita del usuario (RF-12): el único camino que crea una orden. */
  protected confirm(): void {
    const preview = this.preview();
    if (!preview?.canConfirm || this.confirming()) {
      return;
    }
    this.attemptKey ??= newUuid();
    this.confirming.set(true);
    this.error.set(null);

    this.checkout.confirm(preview.previewId, this.attemptKey).subscribe({
      next: (order) => {
        this.attemptKey = null;
        this.cartStore.markEmptied();
        this.toast.success('¡Compra confirmada!', {
          message: `Orden ${order.orderNumber}. Guardá el número para consultarla cuando quieras.`,
          duration: 7000,
        });
        this.router.navigate(['/orders', order.orderNumber]);
      },
      error: (err) => {
        this.confirming.set(false);
        const apiError = toApiError(err);
        this.error.set(apiError);
        // Sin respuesta (red o 5xx) no se sabe si la orden se creó: el reintento usa la misma key
        // y, si se había creado, el backend devuelve esa misma orden.
        if (apiError.status !== 0 && apiError.status < 500) {
          this.attemptKey = null;
        }
        if (apiError.code && REFRESH_PREVIEW_CODES.has(apiError.code)) {
          this.requestPreview(apiError);
        }
      },
    });
  }

  private requestPreview(keepError: ApiError | null = null): void {
    this.loadingPreview.set(true);
    this.error.set(keepError);
    this.checkout.preview(this.toRequest()).subscribe({
      next: (preview) => {
        this.loadingPreview.set(false);
        this.preview.set(preview);
        this.attemptKey = null;
        this.step.set('review');
      },
      error: (err) => {
        this.loadingPreview.set(false);
        const apiError = toApiError(err);
        this.applyFieldErrors(apiError);
        if (this.guided && ['fullName', 'email', 'phone'].some((key) => this.form.get(key)?.invalid)) {
          this.contactStep.set(true);
        }
        // Si el resumen nuevo falla (p. ej. el carrito ya quedó vacío), se muestran los dos motivos.
        this.error.set(keepError ? { ...apiError, detail: keepError.message } : apiError);
        this.preview.set(null);
        this.step.set('form');
        if (apiError.code === 'CART_EMPTY') {
          this.cartStore.load().subscribe({ error: () => undefined });
        }
      },
    });
  }

  private toRequest(): CheckoutRequest {
    const v = this.form.getRawValue();
    return {
      customer: { fullName: v.fullName.trim(), email: v.email.trim(), phone: v.phone.trim() },
      fulfillment:
        v.method === 'PICKUP'
          ? { method: 'PICKUP', pickupWarehouseId: v.pickupWarehouseId }
          : {
              method: 'SHIPPING',
              shippingAddress: {
                street: v.street.trim(),
                city: v.city.trim() || null,
                department: v.department.trim() || null,
                notes: v.notes.trim() || null,
              },
            },
    };
  }

  private applyMethod(method: FulfillmentMethod): void {
    const c = this.form.controls;
    const address = [c.street, c.city, c.department, c.notes];
    if (method === 'PICKUP') {
      address.forEach((control) => control.disable());
      c.pickupWarehouseId.enable();
    } else {
      address.forEach((control) => control.enable());
      c.pickupWarehouseId.disable();
    }
  }

  private applyFieldErrors(error: ApiError): void {
    for (const [field, messages] of Object.entries(error.fieldErrors)) {
      const name = FIELD_CONTROLS[field] as keyof typeof this.form.controls | undefined;
      if (name && messages.length) {
        const control = this.form.controls[name];
        control.setErrors({ ...control.errors, server: messages[0] });
        control.markAsTouched();
      }
    }
  }

  protected lineKey(line: CartLine): string {
    return line.product.productId;
  }
}
