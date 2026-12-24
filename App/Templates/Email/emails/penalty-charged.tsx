import { Link } from '@react-email/components';
import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface PenaltyChargedEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  amount: string;
  charityName: string;
  habitName: string;
  chargeDate: string;
}

export const PenaltyChargedEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  amount = '{{ amount }}',
  charityName = '{{ charityName }}',
  habitName = '{{ habitName }}',
  chargeDate = '{{ chargeDate }}',
}: PenaltyChargedEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax stake receipt"
      previewText={`You missed ${habitName}. We charged your ${amount} stake.`}
    >
      <Headline>Your stake was charged</Headline>
      <Lead>
        Hi {userName}, you missed <b>{habitName}</b>. So your {amount} stake went to <b>{charityName}</b>.
      </Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="nap"
        amount={amount}
        amountLabel="Amount charged"
        rows={[
          { label: 'Goes to', value: charityName },
          { label: 'Habit', value: habitName },
          { label: 'Charged on', value: chargeDate },
        ]}
      />
      <CallToAction buttonText="Open LazyTax" buttonUrl={`${baseUrl}/app`} />
      <Paragraph>One miss is okay. Your next check-in is a fresh start.</Paragraph>
      <Paragraph>
        <b>Is this a mistake?</b> Tell us within 14 days and we&apos;ll look into it.
      </Paragraph>
      <Paragraph>
        <Link href={`${baseUrl}/legal/refund`} className="text-link underline">
          Read our refund policy
        </Link>
      </Paragraph>
    </EmailLayout>
  );
};

PenaltyChargedEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  amount: '$5.00',
  charityName: 'Doctors Without Borders',
  habitName: 'Morning run',
  chargeDate: '12 July 2026',
} as PenaltyChargedEmailProps;

export default PenaltyChargedEmail;
