import { Link } from '@react-email/components';
import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface SubscriptionReceiptEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  tier: string;
  amount: string;
  chargeDate: string;
  nextBillingDate: string;
}

export const SubscriptionReceiptEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  tier = '{{ tier }}',
  amount = '{{ amount }}',
  chargeDate = '{{ chargeDate }}',
  nextBillingDate = '{{ nextBillingDate }}',
}: SubscriptionReceiptEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax plan receipt"
      previewText={`You paid ${amount} for LazyTax ${tier} on ${chargeDate}.`}
    >
      <Headline>Your plan receipt</Headline>
      <Lead>
        Hi {userName}, we got your payment. Your {tier} plan is active.
      </Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="sit"
        amount={amount}
        amountLabel="Amount paid"
        rows={[
          { label: 'Plan', value: tier },
          { label: 'Paid on', value: chargeDate },
          { label: 'Next payment', value: nextBillingDate },
        ]}
      />
      <CallToAction buttonText="Manage your plan" buttonUrl={`${baseUrl}/billing`} />
      <Paragraph>
        <b>New here and not for you?</b> You can ask for a refund within 7 days of your first payment.
      </Paragraph>
      <Paragraph>
        <b>See a wrong charge?</b> Tell us within 30 days.
      </Paragraph>
      <Paragraph>
        <Link href={`${baseUrl}/legal/refund`} className="text-link underline">
          Read our refund policy
        </Link>
      </Paragraph>
    </EmailLayout>
  );
};

SubscriptionReceiptEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  tier: 'Pro',
  amount: '$4.99',
  chargeDate: '12 July 2026',
  nextBillingDate: '12 August 2026',
} as SubscriptionReceiptEmailProps;

export default SubscriptionReceiptEmail;
