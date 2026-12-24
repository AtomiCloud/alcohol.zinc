import { Section, Row, Column, Text, Img } from '@react-email/components';

/**
 * Wisp pictures hosted by argon in public/images/email/. Each one sits on top
 * of the blue box. They are decoration, so alt stays empty. No fixed height, so
 * a blocked picture leaves no gap.
 */
const wispWidths = { nap: 200, sit: 119, wave: 116, cheer: 110, puzzled: 111, search: 109 };

export interface ReceiptRow {
  label: string;
  value: string;
}

interface ReceiptCardProps {
  baseUrl: string;
  wisp: keyof typeof wispWidths;
  /** Big amount at the top of the box. Leave out when no money is involved. */
  amount?: string;
  /** Small label above the amount, such as "Amount paid". */
  amountLabel?: string;
  /** One label and value per line. */
  rows: ReceiptRow[];
}

export const ReceiptCard = ({ baseUrl, wisp, amount, amountLabel, rows }: ReceiptCardProps) => {
  return (
    <>
      <Img
        src={`${baseUrl}/images/email/wisp-${wisp}.png`}
        alt=""
        width={wispWidths[wisp]}
        className="mx-auto h-auto"
      />
      <Section className="table-fixed bg-tint border border-solid border-rim rounded-[14px] py-2">
        {amount && (
          <Row className="table-fixed">
            <Column className="px-4 pt-2 pb-3 text-center">
              <Text className="text-[15px] leading-[1.5] text-muted m-0">{amountLabel}</Text>
              <Text className="text-[40px] leading-[48px] font-bold text-ink m-0 break-words">{amount}</Text>
            </Column>
          </Row>
        )}
        {rows.map((row, i) => (
          <Row key={row.label} className="table-fixed">
            <Column
              className={`w-[38%] pl-4 pr-1 py-2 align-top ${amount || i > 0 ? 'border-0 border-t border-solid border-rim' : ''}`}
            >
              <Text className="text-[15px] leading-[24px] text-muted m-0 break-words">{row.label}</Text>
            </Column>
            <Column
              className={`pr-2 py-2 align-top ${amount || i > 0 ? 'border-0 border-t border-solid border-rim' : ''}`}
            >
              <Text className="text-[16px] leading-[24px] font-semibold text-ink m-0 break-words">{row.value}</Text>
            </Column>
          </Row>
        ))}
      </Section>
    </>
  );
};
