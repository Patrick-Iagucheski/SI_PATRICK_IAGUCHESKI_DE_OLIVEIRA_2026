namespace WebAppERP.DTOs.Vendas;

// Parcela da venda no Contas a Receber. A previa do bloco Parcelas da tela e os
// titulos gerados ao finalizar saem do mesmo calculo
// (ContaAReceberBusiness.CalcularParcelasDaVenda), entao a tela mostra
// exatamente o que vai ser gravado.
public class ParcelaVendaDTO
{
    public int NrParcela { get; set; }
    public int Quantidade { get; set; }
    public DateOnly? DtVencimento { get; set; }
    public decimal VlValor { get; set; }
    public int? IdFormaPagamento { get; set; }
    public string? DsFormaPagamento { get; set; }

    // Parcela sem prazo: ja nasce recebida junto com a venda.
    public bool AVista { get; set; }

    // Situacao do titulo ja gravado (venda finalizada ou cancelada); null na previa.
    public string? DsStatus { get; set; }
}
